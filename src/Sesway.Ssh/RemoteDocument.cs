using System.Security.Cryptography;
using System.Text;
using Renci.SshNet.Sftp;

namespace Sesway.Ssh;

public sealed record RemoteDocument(string Text,string Revision,string Mode,bool Bom,bool Truncated);

public sealed partial class RemoteFiles
{
    private const int EditLimit = 10 * 1024 * 1024;
    private static readonly UTF8Encoding Strict = new(false,true);

    private static void Regular(ISftpFile file)
    {
        if (file.IsSymbolicLink || !file.IsRegularFile) throw new InvalidDataException();
    }

    public async Task<RemoteDocument> ReadDocument(string name,bool tail,CancellationToken token)
    {
        var path = Child(Directory,name);
        var item = await client.GetAsync(path,token);
        Regular(item);
        var limit = tail ? 128 * 1024 : EditLimit;
        if (!tail && item.Length > limit) throw new IOException("tooLarge");
        await using var stream = await client.OpenAsync(path,FileMode.Open,FileAccess.Read,token);
        var offset = Math.Max(0,item.Length - limit);
        if (offset > 0) stream.Seek(offset,SeekOrigin.Begin);
        var bytes = new byte[(int)Math.Min(item.Length,limit)];
        await stream.ReadExactlyAsync(bytes,token);
        if (bytes.Contains((byte)0)) throw new IOException("notText");
        var bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        var start = bom ? 3 : 0;
        if (offset > 0)
        {
            while (start < bytes.Length && (bytes[start] & 192) == 128) start++;
        }
        var mode = Mode(item.Attributes);
        var revision = $"{item.UserId}-{item.GroupId}-{mode}-{item.LastWriteTimeUtc.Ticks}-{Convert.ToHexString(SHA256.HashData(bytes))}";
        try { return new(Strict.GetString(bytes,start,bytes.Length-start),revision,mode,bom,offset > 0); }
        catch (DecoderFallbackException) { throw new IOException("notText"); }
    }

    public async Task<RemoteDocument> SaveDocument(string name,string expected,string text,bool bom,CancellationToken token,bool backup = false)
    {
        var folder = Directory;
        var path = Child(folder,name);
        if (text.Contains('\0')) throw new IOException("notText");
        if (Strict.GetByteCount(text) + (bom ? 3 : 0) > EditLimit)
            throw new IOException("tooLarge");
        var contents = Strict.GetBytes(bom ? "\uFEFF" + text : text);
        var create = expected.Length == 0;
        ISftpFile? original = null;
        if (create)
        {
            if (await client.ExistsAsync(path,token)) throw new IOException("exists");
        }
        else
        {
            original = await client.GetAsync(path,token);
            Regular(original);
            if (original.Attributes.IsUIDBitSet || original.Attributes.IsGroupIDBitSet || original.Attributes.IsStickyBitSet)
                throw new IOException("ownerMismatch");
            var previous = await ReadDocument(name,false,token);
            if (previous.Revision != expected) throw new IOException("remoteChanged");
            if (backup)
            {
                var suffix = $".{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.bak";
                await SaveDocument("."+name+suffix,"",previous.Text,previous.Bom,token);
            }
        }

        // Stage privately in the same directory. Never delete the original as a fallback.
        var temp = Child(folder,".sesway-edit-" + Guid.NewGuid());
        var target = await client.OpenAsync(temp,FileMode.CreateNew,FileAccess.Write,token);
        try
        {
            await using (target)
            {
                client.ChangePermissions(temp,600);
                await target.WriteAsync(contents,token);
                await target.FlushAsync(token);
            }
            var staged = await client.GetAsync(temp,token);
            Regular(staged);
            if (staged.Length != contents.Length) throw new IOException("remoteChanged");
            if (original != null)
            {
                if (original.UserId != staged.UserId || original.GroupId != staged.GroupId)
                    throw new IOException("ownerMismatch");
                client.ChangePermissions(temp,short.Parse(Mode(original.Attributes),System.Globalization.CultureInfo.InvariantCulture));
                if ((await ReadDocument(name,false,token)).Revision != expected) throw new IOException("remoteChanged");
            }
            token.ThrowIfCancellationRequested();
            if (create) await client.RenameFileAsync(temp,path,token);
            else client.RenameFile(temp,path,true);
        }
        catch
        {
            try { await client.DeleteFileAsync(temp,CancellationToken.None); }
            catch (Exception) { /* Disconnected or rename already committed. */ }
            throw;
        }
        var actual = await ReadDocument(name,false,token);
        if (actual.Text != text || actual.Bom != bom) throw new IOException("remoteChanged");
        return actual;
    }
}
