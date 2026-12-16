using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HostDesk.Core;
using Renci.SshNet;

namespace HostDesk.Ssh;

public sealed record KeyInfo(Guid Id, string Name, string Public, string Fingerprint, int Bits, DateTimeOffset Created);

public sealed class KeyVault(string folder, Func<byte[],byte[]> protect, Func<byte[],byte[]> unprotect)
{
    private sealed record StoredKey(KeyInfo Info, byte[] Protected);
    private string PathFor(Guid id) => Path.Combine(folder,id.ToString("N") + ".key");

    private static StoredKey Read(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 2 * 1024 * 1024) throw new InvalidDataException();
        return JsonSerializer.Deserialize<StoredKey>(stream,Store.Json) ?? throw new InvalidDataException();
    }

    public KeyInfo[] List()
    {
        Directory.CreateDirectory(folder);
        return Directory.EnumerateFiles(folder,"*.key").Take(500).Select(p => Read(p).Info).ToArray();
    }

    public static KeyInfo Describe(PrivateKeyFile file, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120 || name.Any(char.IsControl))
            throw new InvalidDataException();
        var blob = file.HostKeyAlgorithms.First().Data;
        var type = Encoding.ASCII.GetString(blob,4,BinaryPrimitives.ReadInt32BigEndian(blob));
        if (type is not ("ssh-ed25519" or "ssh-rsa" or "ecdsa-sha2-nistp256" or "ecdsa-sha2-nistp384" or "ecdsa-sha2-nistp521"))
            throw new InvalidDataException();
        var fingerprint = "SHA256:" + Convert.ToBase64String(SHA256.HashData(blob)).TrimEnd('=');
        return new(Guid.NewGuid(),name,$"{type} {Convert.ToBase64String(blob)}",fingerprint,file.Key.KeyLength,DateTimeOffset.UtcNow);
    }

    public void Import(string path, string name, string passphrase)
    {
        using var source = File.OpenRead(path);
        if (source.Length > 1024*1024 || List().Length >= 500) throw new InvalidDataException();
        var bytes = new byte[source.Length];
        try
        {
            source.ReadExactly(bytes);
            using var stream = new MemoryStream(bytes);
            using var key = new PrivateKeyFile(stream, passphrase);
            var info = Describe(key,name);
            var target = PathFor(info.Id);
            try
            {
                File.WriteAllBytes(target + ".new",JsonSerializer.SerializeToUtf8Bytes(new StoredKey(info,protect(bytes)),Store.Json));
                File.Move(target + ".new",target);
            }
            finally { File.Delete(target + ".new"); }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public PrivateKeyFile Unlock(Guid id, string passphrase)
    {
        var stored = Read(PathFor(id));
        var bytes = unprotect(stored.Protected);
        try
        {
            using var stream = new MemoryStream(bytes);
            var file = new PrivateKeyFile(stream,passphrase);
            if (Describe(file,stored.Info.Name).Fingerprint == stored.Info.Fingerprint) return file;
            file.Dispose();
            throw new InvalidDataException();
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Remove(Guid id) => File.Delete(PathFor(id));
}
