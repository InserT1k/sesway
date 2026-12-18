using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Sesway.Linux;

// Linux replacement for CurrentUser DPAPI. A random 256-bit key lives in the desktop keyring
// (Secret Service: GNOME Keyring, KWallet), which the login password unlocks, the same way
// Windows ties DPAPI to the sign-in. Data is sealed with AES-GCM under that key.
//
// Without a keyring (minimal desktops, some tiling WMs) the key is kept in a 0600 file in the
// user's data folder. That protects against other local users, not against someone who copies
// the home folder, so the file backend is recorded and the app says so in the journal.
// A marker remembers which backend created the key: if the keyring disappears later, Sesway
// stops with an error instead of silently starting with a new, empty key.
internal sealed class KeyProtector
{
    private const byte Version = 1;
    private readonly byte[] key;
    public string Backend { get; }

    private KeyProtector(byte[] key, string backend)
    {
        this.key = key;
        Backend = backend;
    }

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

    public static KeyProtector Open(string folder)
    {
        var marker = Path.Combine(folder,"key-backend");
        var recorded = File.Exists(marker) ? File.ReadAllText(marker).Trim() : null;
        var file = Path.Combine(folder,"local.key");
        if (recorded is null or "secret-service")
        {
            try
            {
                if (Keyring.Lookup() is { } saved) return new(Convert.FromBase64String(saved),"secret-service");
                if (recorded == null)
                {
                    var created = RandomNumberGenerator.GetBytes(32);
                    Keyring.Store(Convert.ToBase64String(created));
                    if (Keyring.Lookup() != Convert.ToBase64String(created)) throw new IOException("keyring");
                    Write(marker,"secret-service"u8);
                    return new(created,"secret-service");
                }
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or IOException)
            {
                if (recorded != null) throw new IOException("keyring",error);
            }
            if (recorded != null) throw new IOException("keyring");
        }
        if (File.Exists(file))
        {
            CheckPrivate(file);
            var stored = File.ReadAllBytes(file);
            if (stored.Length != 32) throw new CryptographicException();
            return new(stored,"file");
        }
        var fresh = RandomNumberGenerator.GetBytes(32);
        Write(file,fresh);
        Write(marker,"file"u8);
        return new(fresh,"file");
    }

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

    private static void CheckPrivate(string path)
    {
        var mode = File.GetUnixFileMode(path);
        if ((mode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite)) != 0)
            throw new UnauthorizedAccessException();
    }

    // Minimal libsecret binding: one schema, one attribute, one stored secret.
    private static class Keyring
    {
        private const string Secret = "libsecret-1.so.0";
        private const string GLib = "libglib-2.0.so.0";
        private const string Schema = "com.sesway.LocalKey";
        private const string Attribute = "purpose";
        private const string Purpose = "data-protection";

        [DllImport(Secret)] private static extern nint secret_schema_newv(string name, int flags, nint attributes);
        [DllImport(Secret)] private static extern void secret_schema_unref(nint schema);
        [DllImport(Secret)] private static extern bool secret_password_storev_sync(nint schema, nint attributes, string? collection,
            string label, string password, nint cancellable, out nint error);
        [DllImport(Secret)] private static extern nint secret_password_lookupv_sync(nint schema, nint attributes, nint cancellable, out nint error);
        [DllImport(Secret)] private static extern void secret_password_free(nint password);
        [DllImport(GLib)] private static extern nint g_hash_table_new(nint hash, nint equal);
        [DllImport(GLib)] private static extern void g_hash_table_insert(nint table, nint key, nint value);
        [DllImport(GLib)] private static extern void g_hash_table_unref(nint table);
        [DllImport(GLib)] private static extern void g_error_free(nint error);

        private static nint Table()
        {
            var glib = NativeLibrary.Load(GLib);
            return g_hash_table_new(NativeLibrary.GetExport(glib,"g_str_hash"),NativeLibrary.GetExport(glib,"g_str_equal"));
        }

        private static T With<T>(Func<nint,nint,T> action)
        {
            var name = Marshal.StringToCoTaskMemUTF8(Attribute);
            var value = Marshal.StringToCoTaskMemUTF8(Purpose);
            nint types = 0, attributes = 0, schema = 0;
            try
            {
                types = Table();
                g_hash_table_insert(types,name,0); // SECRET_SCHEMA_ATTRIBUTE_STRING
                schema = secret_schema_newv(Schema,0,types);
                attributes = Table();
                g_hash_table_insert(attributes,name,value);
                return action(schema,attributes);
            }
            finally
            {
                if (schema != 0) secret_schema_unref(schema);
                if (attributes != 0) g_hash_table_unref(attributes);
                if (types != 0) g_hash_table_unref(types);
                Marshal.FreeCoTaskMem(name);
                Marshal.FreeCoTaskMem(value);
            }
        }

        public static string? Lookup() => With((schema,attributes) =>
        {
            var found = secret_password_lookupv_sync(schema,attributes,0,out var error);
            if (error != 0)
            {
                g_error_free(error);
                throw new IOException("keyring");
            }
            if (found == 0) return null;
            try { return Marshal.PtrToStringUTF8(found); }
            finally { secret_password_free(found); }
        });

        public static void Store(string password) => With((schema,attributes) =>
        {
            if (!secret_password_storev_sync(schema,attributes,null,"Sesway local data key",password,0,out var error))
            {
                if (error != 0) g_error_free(error);
                throw new IOException("keyring");
            }
            return true;
        });
    }
}
