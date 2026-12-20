using System.Buffers.Binary;
using Renci.SshNet.Security;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Sesway.Ssh;

// Opens a private key file and tells apart the three ways it can fail: the file is not a private
// key, the key type is one Sesway cannot sign with, or the passphrase is wrong. Without this a
// correct passphrase for an unsupported key looked exactly like a wrong one.
public static class KeyFile
{
    public static readonly string[] Supported =
        ["ssh-ed25519","ssh-rsa","ecdsa-sha2-nistp256","ecdsa-sha2-nistp384","ecdsa-sha2-nistp521"];

    // Fails with IOException "keyPublic" or "keyUnsupported" before anyone is asked for a passphrase.
    public static void Check(byte[] content)
    {
        var text = Encoding.UTF8.GetString(content).TrimStart('\uFEFF').TrimStart();
        var first = text.Split('\n',2)[0].Trim();
        if (first.StartsWith("ssh-",StringComparison.Ordinal) || first.StartsWith("ecdsa-",StringComparison.Ordinal)
            || first.StartsWith("sk-",StringComparison.Ordinal) || first.StartsWith("---- BEGIN SSH2 PUBLIC KEY",StringComparison.Ordinal))
            throw new IOException("keyPublic");
        var type = first.StartsWith("PuTTY-User-Key-File-",StringComparison.Ordinal) ? first[(first.IndexOf(':') + 1)..].Trim()
            : first.Contains("BEGIN DSA PRIVATE KEY",StringComparison.Ordinal) ? "ssh-dss"
            : first.Contains("BEGIN OPENSSH PRIVATE KEY",StringComparison.Ordinal) ? OpenSshType(text)
            : null;
        if (type != null && !Supported.Contains(type)) throw new KeyTypeException();
    }

    // The key type of the OpenSSH format sits in the unencrypted public part.
    private static string? OpenSshType(string text)
    {
        try
        {
            var body = string.Concat(text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("-----")));
            ReadOnlySpan<byte> data = Convert.FromBase64String(body);
            var magic = "openssh-key-v1\0"u8;
            if (!data.StartsWith(magic)) return null;
            data = data[magic.Length..];
            for (var i = 0; i < 3; i++) Skip(ref data);
            if (BinaryPrimitives.ReadUInt32BigEndian(data) < 1) return null;
            data = data[4..];
            var blob = Next(ref data);
            return Encoding.ASCII.GetString(Next(ref blob));
        }
        catch (Exception e) when (e is FormatException or ArgumentException or IndexOutOfRangeException) { return null; }
    }

    private static ReadOnlySpan<byte> Next(ref ReadOnlySpan<byte> data)
    {
        var length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data));
        var value = data.Slice(4,length);
        data = data[(4 + length)..];
        return value;
    }

    private static void Skip(ref ReadOnlySpan<byte> data) => Next(ref data);

    // True when the key needs a passphrase. Throws for a file that cannot be used at all.
    public static bool Encrypted(Func<string,PrivateKeyFile> read)
    {
        try
        {
            read("").Dispose();
            return false;
        }
        catch (SshPassPhraseNullOrEmptyException) { return true; }
        catch (Exception e) when (Unsupported(e)) { throw new KeyTypeException(); }
        catch (SshException) { throw new IOException("keyFailed"); }
        // An encrypted PKCS#8 key only fails to decrypt with an empty passphrase.
        catch (Exception e) when (e is not (IOException or InvalidDataException or OperationCanceledException or UnauthorizedAccessException)) { return true; }
    }

    // Opens the key with a passphrase. Null means the passphrase is wrong.
    public static PrivateKeyFile? Open(Func<string,PrivateKeyFile> read, string passphrase)
    {
        try { return read(passphrase); }
        catch (Exception e) when (Unsupported(e)) { throw new KeyTypeException(); }
        catch (Exception e) when (e is not (IOException or InvalidDataException or OperationCanceledException or UnauthorizedAccessException)) { return null; }
    }

    private static bool Unsupported(Exception e) =>
        e is NotSupportedException || e is SshException && e.Message.Contains("not supported",StringComparison.OrdinalIgnoreCase);
}

// The key file is fine, but SSH.NET cannot use its type (DSA, FIDO security keys and the like).
public sealed class KeyTypeException() : IOException("keyUnsupported");

// A private key as Sesway offers it to servers. RSA signs only with SHA-2 (rsa-sha2-512, then
// rsa-sha2-256), as agent keys already do: SHA-1 "ssh-rsa" signatures are refused by system crypto
// policies such as Fedora's, and SSH.NET used them whenever a server did not list its signature
// algorithms, which failed before the server was even asked. Legacy profiles keep ssh-rsa.
public sealed class OfferedKey(IPrivateKeySource key, bool legacy) : IPrivateKeySource
{
    public IReadOnlyCollection<HostAlgorithm> HostKeyAlgorithms { get; } =
        legacy ? key.HostKeyAlgorithms : key.HostKeyAlgorithms.Where(a => a.Name != "ssh-rsa").ToArray();
}
