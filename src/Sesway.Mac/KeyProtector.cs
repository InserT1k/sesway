using System.Security.Cryptography;
using System.Diagnostics;

namespace Sesway.Mac;

// macOS replacement for CurrentUser DPAPI. A random 256-bit key lives in the user's login
// Keychain, which the Mac sign-in unlocks, the same way Windows ties DPAPI to the sign-in.
// Data is sealed with AES-GCM under that key (same format as the Linux app).
//
// Sesway reaches the Keychain through Apple's own /usr/bin/security tool, not the Keychain
// API in-process. The .NET JIT makes macOS treat an ad-hoc signed app as "invalidly signed",
// and the Keychain then refuses it its own items without even asking the user. The tool is
// signed by Apple, owns the item, and reads it without prompts, also after Sesway updates.
// As with the Secret Service on Linux, other programs of the same user could ask for the key
// the same way; other users and copies of the disk cannot. The key never appears on a
// command line: it goes to the tool through standard input.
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

    private const string Tool = "/usr/bin/security";

    private static (int Code, string Output) Run(string[] args, string? input = null)
    {
        var start = new ProcessStartInfo(Tool)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = input != null
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("keychain");
        if (input != null)
        {
            process.StandardInput.Write(input);
            process.StandardInput.Close();
        }
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60000))
        {
            process.Kill();
            throw new IOException("keychain timeout");
        }
        // Error text is read so the tool never blocks on a full pipe; it is not shown or logged.
        _ = error.GetAwaiter().GetResult();
        return (process.ExitCode,output.GetAwaiter().GetResult().Trim());
    }

    // errSecItemNotFound as the tool's exit status.
    private const int NotFound = 44;

    public static KeyProtector Open(string folder, string account = "data-protection")
    {
        var marker = Path.Combine(folder,"key-backend");
        var (code,stored) = Run(["find-generic-password","-s",Service,"-a",account,"-w"]);
        if (code == 0)
        {
            byte[] bytes;
            try { bytes = Convert.FromBase64String(stored); }
            catch (FormatException) { throw new CryptographicException(); }
            if (bytes.Length != 32) throw new CryptographicException();
            if (!File.Exists(marker)) Write(marker,"keychain"u8);
            return new(bytes);
        }
        // An existing workspace without its key cannot be opened; never replace the key silently.
        if (code != NotFound || File.Exists(marker)) throw new IOException("keychain " + code);
        var created = RandomNumberGenerator.GetBytes(32);
        // Interactive mode reads the command from standard input, so the key is not visible to
        // other processes in the argument list. Base64 has no spaces or quotes to escape.
        var command = $"add-generic-password -s {Service} -a {account} -l \"Sesway local data key\" -j \"Protects Sesway profiles and passwords on this Mac\" -w {Convert.ToBase64String(created)}\n";
        (code,_) = Run(["-q","-i"],command);
        var (check,saved) = Run(["find-generic-password","-s",Service,"-a",account,"-w"]);
        if (code != 0 || check != 0 || saved != Convert.ToBase64String(created)) throw new IOException("keychain add " + code + "/" + check);
        Write(marker,"keychain"u8);
        return new(created);
    }

    // Used by the automated test only: it creates its own key and must not leave it behind.
    public static void Remove(string account) => Run(["delete-generic-password","-s",Service,"-a",account]);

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
