using System.Diagnostics;
using HostDesk.Core;
using Renci.SshNet;

namespace HostDesk.Ssh;

public sealed record Entry(string Name, bool Directory, bool Link, bool Regular, long Size,
    DateTime Modified, string Mode, int Owner);

public sealed class RemoteFiles(SftpClient client)
{
    public string Directory => client.WorkingDirectory;
    public async Task<List<Entry>> List(string path, CancellationToken token)
    {
        if (path.Length > 4096 || path.Any(char.IsControl)) throw new InvalidDataException();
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

    private static string Mode(Renci.SshNet.Sftp.SftpFileAttributes a)
    {
        static int Bits(bool read, bool write, bool execute) =>
            (read ? 4 : 0) + (write ? 2 : 0) + (execute ? 1 : 0);
        return $"{Bits(a.OwnerCanRead, a.OwnerCanWrite, a.OwnerCanExecute)}" +
            $"{Bits(a.GroupCanRead, a.GroupCanWrite, a.GroupCanExecute)}" +
            $"{Bits(a.OthersCanRead, a.OthersCanWrite, a.OthersCanExecute)}";
    }

    private static async Task Copy(Stream input, Stream output, long length, Action<long,long> progress, CancellationToken token)
    {
        var buffer = new byte[65536];
        long total = 0;
        var timer = Stopwatch.StartNew();
        int count;
        while ((count = await input.ReadAsync(buffer, token)) != 0)
        {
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

    public async Task Upload(string local, Action<long,long> progress, CancellationToken token)
    {
        var name = Path.GetFileName(local);
        if (!SafeName.Valid(name)) throw new InvalidDataException();
        if (await client.ExistsAsync(name, token)) throw new IOException("exists");
        await using var source = File.OpenRead(local);
        var temp = ".hostdesk-" + Guid.NewGuid();
        var target = await client.OpenAsync(temp, FileMode.CreateNew, FileAccess.Write, token);
        try
        {
            await using (target) await Copy(source, target, source.Length, progress, token);
            token.ThrowIfCancellationRequested();
            await client.RenameFileAsync(temp, name, token);
        }
        catch
        {
            try { await client.DeleteFileAsync(temp, CancellationToken.None); }
            catch (Exception) { /* Best effort after transport loss. */ }
            throw;
        }
    }

    public async Task Download(string name, string local, Action<long,long> progress, CancellationToken token)
    {
        if (!SafeName.Valid(name)) throw new InvalidDataException();
        var attributes = await client.GetAttributesAsync(name, token);
        if (attributes.IsSymbolicLink || !attributes.IsRegularFile) throw new InvalidDataException();
        var temp = Path.Combine(Path.GetDirectoryName(local)!, ".hostdesk-" + Guid.NewGuid());
        await using var source = await client.OpenAsync(name, FileMode.Open, FileAccess.Read, token);
        var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        try
        {
            await using (target) await Copy(source, target, attributes.Size, progress, token);
            token.ThrowIfCancellationRequested();
            File.Move(temp, local, true);
        }
        finally { File.Delete(temp); }
    }
}
