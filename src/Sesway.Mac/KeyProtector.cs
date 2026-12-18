using System.Security.Cryptography;
using Foundation;
using Security;

namespace Sesway.Mac;

// macOS replacement for CurrentUser DPAPI. A random 256-bit key lives in the user's login
// Keychain, which the Mac sign-in unlocks, the same way Windows ties DPAPI to the sign-in.
// Data is sealed with AES-GCM under that key (same format as the Linux app).
//
// Sesway has no Apple developer certificate, so the Keychain recognises it only by its ad-hoc
// signature. After an update macOS may ask once whether Sesway may read its key again.
// A marker file remembers that a key was created: if the Keychain item disappears later,
// Sesway stops with an error instead of silently starting with a new, empty key.
internal sealed class KeyProtector
{
    private const byte Version = 1;
    private const string Service = "com.sesway.Sesway";
    private readonly byte[] key;

    private KeyProtector(byte[] key) => this.key = key;

    public byte[] Protect(byte[] data)
    {
        var result = new byte[29 + data.Length];
        result[0] = Version;
        RandomNumberGenerator.Fill(result.AsSpan(1,12));
        using var cipher = new AesGcm(key,16);
        cipher.Encrypt(result.AsSpan(1,12),data,result.AsSpan(29),result.AsSpan(13,16),"Sesway local data"u8);
        return result;
    }

    public byte[] Unprotect(byte[] data)
    {
        if (data.Length < 29 || data[0] != Version) throw new CryptographicException();
        var result = new byte[data.Length - 29];
        using var cipher = new AesGcm(key,16);
        cipher.Decrypt(data.AsSpan(1,12),data.AsSpan(29),data.AsSpan(13,16),result,"Sesway local data"u8);
        return result;
    }

    private static SecRecord Query(string account) => new(SecKind.GenericPassword) { Service = Service, Account = account };

    public static KeyProtector Open(string folder, string account = "data-protection")
    {
        var marker = Path.Combine(folder,"key-backend");
        var stored = SecKeyChain.QueryAsData(Query(account),false,out var status);
        if (status == SecStatusCode.Success && stored != null)
        {
            var bytes = stored.ToArray();
            if (bytes.Length != 32) throw new CryptographicException();
            if (!File.Exists(marker)) Write(marker,"keychain"u8);
            return new(bytes);
        }
        // An existing workspace without its key cannot be opened; never replace the key silently.
        if (status != SecStatusCode.ItemNotFound || File.Exists(marker)) throw new IOException("keychain " + status);
        var created = RandomNumberGenerator.GetBytes(32);
        var record = new SecRecord(SecKind.GenericPassword)
        {
            Service = Service,
            Account = account,
            Label = "Sesway local data key",
            Description = "Protects Sesway profiles and passwords on this Mac",
            ValueData = NSData.FromArray(created),
        };
        // The login (file-based) Keychain: it never syncs to iCloud, and an app without an Apple
        // team ID cannot use the data-protection Keychain.
        var added = SecKeyChain.Add(record);
        if (added != SecStatusCode.Success) throw new IOException("keychain " + added);
        var check = SecKeyChain.QueryAsData(Query(account),false,out status);
        if (status != SecStatusCode.Success || check == null) throw new IOException("keychain read back " + status);
        if (!check.ToArray().AsSpan().SequenceEqual(created)) throw new IOException("keychain read back " + check.Length + " bytes");
        Write(marker,"keychain"u8);
        return new(created);
    }

    // Used by the automated test only: it creates its own key and must not leave it behind.
    public static void Remove(string account) => SecKeyChain.Remove(Query(account));

    private static void Write(string path, ReadOnlySpan<byte> content)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        };
        using var stream = new FileStream(path,options);
        stream.Write(content);
        stream.Flush(true);
    }
}
