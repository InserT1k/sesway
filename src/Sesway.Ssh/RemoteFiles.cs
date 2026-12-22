using System.Diagnostics;
using System.Text;
using Sesway.Core;
using Renci.SshNet;

namespace Sesway.Ssh;

public sealed record Entry(string Name, bool Directory, bool Link, bool Regular, long Size,
    DateTime Modified, string Mode, int Owner);

public sealed record LocalTargetState(bool Exists, DateTime WriteTime, long Length)
{
    public static LocalTargetState Read(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists) return new(false,default,0);
        if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
        return new(true,file.LastWriteTimeUtc,file.Length);
    }
}

public sealed class TransferCheckpoint
{
    internal string? Temporary;
    internal string? Stamp;
}

public sealed partial class RemoteFiles(SftpClient client)
{
    public string Directory => client.WorkingDirectory;
    public async Task<List<Entry>> List(string path, CancellationToken token)
    {
        if (path.Length > 4096 || path.Any(char.IsControl)) throw new InvalidDataException();
        var previous = client.WorkingDirectory;
        try
        {
            await client.ChangeDirectoryAsync(path, token);
            List<Entry> entries = [];
            await foreach (var file in client.ListDirectoryAsync(".", token))
            {
                if (file.Name is "." or "..") continue;
                if (entries.Count >= 10000 || file.Name.Length > 255 || file.Name.Contains('/'))
                    throw new InvalidDataException();
                entries.Add(new(file.Name, file.IsDirectory, file.IsSymbolicLink, file.IsRegularFile,
                    file.Length, file.LastWriteTimeUtc, Mode(file.Attributes), file.UserId));
            }
            return entries;
        }
        catch
        {
            // A folder that cannot be listed leaves the panel, and later operations, in the previous one.
            if (client.IsConnected && client.WorkingDirectory != previous)
            {
                try { await client.ChangeDirectoryAsync(previous, CancellationToken.None); }
                catch (Exception) { /* The previous folder is gone or the connection dropped. */ }
            }
            throw;
        }
    }

    private static string Mode(Renci.SshNet.Sftp.SftpFileAttributes a)
    {
        static int Bits(bool read, bool write, bool execute) =>
            (read ? 4 : 0) + (write ? 2 : 0) + (execute ? 1 : 0);
        return $"{Bits(a.OwnerCanRead, a.OwnerCanWrite, a.OwnerCanExecute)}" +
            $"{Bits(a.GroupCanRead, a.GroupCanWrite, a.GroupCanExecute)}" +
            $"{Bits(a.OthersCanRead, a.OthersCanWrite, a.OthersCanExecute)}";
    }

    private static string Child(string folder, string name)
    {
        if (name is "" or "." or ".." || name.Contains('/') || name.Any(char.IsControl) ||
            name.Length > 255 || !folder.StartsWith('/') || folder.Any(char.IsControl)) throw new InvalidDataException();
        return folder.TrimEnd('/') + "/" + name;
    }

    // Links inside a folder are removed themselves; what they point to is never touched.
    private async Task RemoveTree(string path,int depth,CancellationToken token)
    {
        if (depth > 64) throw new InvalidDataException();
        List<Renci.SshNet.Sftp.ISftpFile> children = [];
        await foreach (var item in client.ListDirectoryAsync(path,token))
            if (item.Name is not ("." or "..")) children.Add(item);
        foreach (var item in children)
        {
            if (item.IsDirectory && !item.IsSymbolicLink) await RemoveTree(Child(path,item.Name),depth+1,token);
            // Not client.DeleteFileAsync: it resolves the path first and would delete the target of a link.
            else await item.DeleteAsync(token);
        }
        await client.DeleteDirectoryAsync(path,token);
    }

    public async Task Manage(string action, string name, string value, CancellationToken token)
    {
        var path = Child(Directory,name);
        if (action == "newFolder")
        {
            await client.CreateDirectoryAsync(path,token);
            return;
        }
        var item = await client.GetAsync(path,token);
        if (item.IsSymbolicLink || !item.IsRegularFile && !item.IsDirectory) throw new InvalidDataException();
        switch (action)
        {
            case "removeFile":
                if (item.IsDirectory) await RemoveTree(path,0,token);
                else await client.DeleteFileAsync(path,token);
                break;
            case "renameFile":
                var destination = Child(Directory,value);
                if (await client.ExistsAsync(destination,token)) throw new IOException("exists");
                await client.RenameFileAsync(path,destination,token);
                break;
            case "permissions":
                if (value.Length != 3 || value.Any(c => c is < '0' or > '7')) throw new InvalidDataException();
                client.ChangePermissions(path,short.Parse(value,System.Globalization.CultureInfo.InvariantCulture));
                break;
            default: throw new InvalidDataException();
        }
    }

    private static async Task Copy(Stream input, Stream output, long length, Action<long,long> progress,
        CancellationToken token, TransferPause? pause,long offset = 0)
    {
        var buffer = new byte[65536];
        long total = offset;
        var timer = Stopwatch.StartNew();
        int count;
        while ((count = await input.ReadAsync(buffer, token)) != 0)
        {
            if (pause != null) await pause.Wait(token);
            total += count;
            if (total > length) throw new IOException();
            await output.WriteAsync(buffer.AsMemory(0, count), token);
            if (timer.ElapsedMilliseconds >= 150)
            {
                progress(total, length);
                timer.Restart();
            }
        }
        if (total != length) throw new IOException();
        await output.FlushAsync(token);
        progress(total, length);
    }

    private static async Task<long> ResumeOffset(Stream input,Stream target,CancellationToken token)
    {
        var count = target.Length;
        if (count > input.Length) throw new IOException("remoteChanged");
        var a = new byte[65536];
        var b = new byte[a.Length];
        long left = count;
        while (left > 0)
        {
            var n = (int)Math.Min(left,a.Length);
            await input.ReadExactlyAsync(a.AsMemory(0,n),token);
            await target.ReadExactlyAsync(b.AsMemory(0,n),token);
            if (!a.AsSpan(0,n).SequenceEqual(b.AsSpan(0,n))) throw new IOException("remoteChanged");
            left -= n;
        }
        return count;
    }

    public async Task Upload(string local, Action<long,long> progress, CancellationToken token,
        TransferPause? pause = null, string? folder = null, string? destination = null, bool replace = false,TransferCheckpoint? checkpoint = null)
    {
        var name = destination ?? Path.GetFileName(local);
        if (!SafeName.Valid(name)) throw new InvalidDataException();
        folder ??= Directory;
        var path = Child(folder,name);
        if (await client.ExistsAsync(path,token))
        {
            if (!replace) throw new IOException("exists");
            var existing = await client.GetAsync(path,token);
            if (!existing.IsRegularFile || existing.IsSymbolicLink) throw new InvalidDataException();
        }
        await using var source = File.OpenRead(local);
        var stamp = path+"|"+source.Length+"|"+File.GetLastWriteTimeUtc(local).Ticks;
        var resume = checkpoint?.Temporary != null && checkpoint.Stamp == stamp &&
            await client.ExistsAsync(checkpoint.Temporary,token);
        var temp = resume ? checkpoint!.Temporary! : Child(folder,".sesway-" + Guid.NewGuid());
        if (resume) Regular(await client.GetAsync(temp,token));
        var target = await client.OpenAsync(temp,resume ? FileMode.Open : FileMode.CreateNew,FileAccess.ReadWrite,token);
        if (checkpoint != null) { checkpoint.Stamp = stamp; checkpoint.Temporary = temp; }
        try
        {
            await using (target)
            {
                if (!resume) client.ChangePermissions(temp,600);
                var start = resume ? await ResumeOffset(source,target,token) : 0;
                await Copy(source,target,source.Length,progress,token,pause,start);
            }
            token.ThrowIfCancellationRequested();
            if (replace) client.RenameFile(temp,path,true);
            else await client.RenameFileAsync(temp,path,token);
        }
        catch
        {
            if (checkpoint != null && (!client.IsConnected || token.IsCancellationRequested)) throw;
            try { await client.DeleteFileAsync(temp, CancellationToken.None); }
            catch (Exception) { /* Best effort after transport loss. */ }
            throw;
        }
    }

    public async Task Download(string name, string local, Action<long,long> progress, CancellationToken token,
        TransferPause? pause = null, string? folder = null, LocalTargetState? targetState = null,TransferCheckpoint? checkpoint = null)
    {
        var path = Child(folder ?? Directory,name);
        var attributes = await client.GetAsync(path,token);
        if (attributes.IsSymbolicLink || !attributes.IsRegularFile) throw new InvalidDataException();
        var expected = targetState ?? LocalTargetState.Read(local);
        if (LocalTargetState.Read(local) != expected) throw new IOException("exists");
        var stamp = path+"|"+attributes.Length+"|"+attributes.LastWriteTimeUtc.Ticks;
        var resume = checkpoint?.Temporary != null && checkpoint.Stamp == stamp && LocalTargetState.Read(checkpoint.Temporary).Exists;
        var temp = resume ? checkpoint!.Temporary! : Path.Combine(Path.GetDirectoryName(local)!, ".sesway-" + Guid.NewGuid());
        await using var source = await client.OpenAsync(path, FileMode.Open, FileAccess.Read, token);
        var target = new FileStream(temp,resume ? FileMode.Open : FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,true);
        if (checkpoint != null) { checkpoint.Stamp = stamp; checkpoint.Temporary = temp; }
        try
        {
            await using (target)
            {
                var start = resume ? await ResumeOffset(source,target,token) : 0;
                await Copy(source,target,attributes.Length,progress,token,pause,start);
            }
            token.ThrowIfCancellationRequested();
            if (LocalTargetState.Read(local) != expected) throw new IOException("exists");
            File.Move(temp,local,expected.Exists);
        }
        finally
        {
            if (checkpoint == null || client.IsConnected && !token.IsCancellationRequested) File.Delete(temp);
        }
    }

    // Downloads a file, or a folder with everything in it, to a path chosen by Sesway.
    // Returns how many links and special files inside the folder were left out.
    public async Task<int> Fetch(string name,string local,Action<long,long> progress,CancellationToken token,
        TransferPause pause,string folder,TransferCheckpoint checkpoint)
    {
        var path = Child(folder,name);
        var item = await client.GetAsync(path,token);
        if (item.IsSymbolicLink || !item.IsDirectory)
        {
            await Download(name,local,progress,token,pause,folder,new(false,default,0),checkpoint);
            return 0;
        }
        List<(string Folder,string Name,string Local,long Size)> files = [];
        var skipped = 0;
        async Task Walk(string source,string target,int depth)
        {
            if (depth > 64) throw new InvalidDataException();
            System.IO.Directory.CreateDirectory(target);
            // Names that differ only in case, or only in characters this system forbids, stay apart.
            HashSet<string> used = new(StringComparer.OrdinalIgnoreCase);
            List<(string Name,string Target)> folders = [];
            await foreach (var entry in client.ListDirectoryAsync(source,token))
            {
                if (entry.Name is "." or "..") continue;
                if (entry.IsSymbolicLink || !entry.IsDirectory && !entry.IsRegularFile) { skipped++; continue; }
                var clean = SafeName.Clean(entry.Name);
                var free = clean;
                for (var i = 1; !used.Add(free); i++) free = SafeName.Numbered(clean,i);
                if (entry.IsDirectory) folders.Add((entry.Name,Path.Combine(target,free)));
                else files.Add((source,entry.Name,Path.Combine(target,free),entry.Length));
                if (files.Count > 100000) throw new InvalidDataException();
            }
            foreach (var next in folders) await Walk(Child(source,next.Name),next.Target,depth+1);
        }
        await Walk(path,local,0);
        long total = files.Sum(f => f.Size),done = 0;
        foreach (var file in files)
        {
            // After a retry the files that already arrived are kept.
            var present = LocalTargetState.Read(file.Local);
            if (!present.Exists || present.Length != file.Size)
                await Download(file.Name,file.Local,(part,_) => progress(done+part,total),token,pause,file.Folder,present);
            done += file.Size;
        }
        progress(total,total);
        return skipped;
    }
}
