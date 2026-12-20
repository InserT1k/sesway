using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sesway.Core;

// Only the derived key stays resident between operations. Decrypt a record on demand.
// On Windows the complete file is additionally protected with CurrentUser DPAPI.
public sealed class PasswordSafe(string directory, Func<byte[],byte[]> protect, Func<byte[],byte[]> unprotect) : IDisposable
{
    private sealed record Envelope(byte[] Salt, Dictionary<Guid,byte[]> Entries, Dictionary<Guid,byte[]>? Sudo = null);
    private readonly string path = Path.Combine(directory,"credentials.v1");
    private readonly object gate = new();
    private byte[]? key;
    private Envelope? envelope;
    // Fixed marker from the HostDesk era. Changing it would make existing safes unreadable.
    private static readonly byte[] Context = "HostDesk vault v1"u8.ToArray();

    public bool Configured => File.Exists(path);
    public bool Locked { get { lock (gate) return key == null && Configured; } }

    private static byte[] Derive(string password, byte[] salt)
    {
        if (password.Length > 1024 || salt.Length != 32) throw new InvalidDataException();
        return Rfc2898DeriveBytes.Pbkdf2(password,salt,600_000,HashAlgorithmName.SHA256,32);
    }

    private static byte[] Seal(byte[] key, ReadOnlySpan<byte> data, Guid id)
    {
        var result = new byte[28 + data.Length];
        RandomNumberGenerator.Fill(result.AsSpan(0,12));
        using var cipher = new AesGcm(key,16);
        cipher.Encrypt(result.AsSpan(0,12),data,result.AsSpan(28),result.AsSpan(12,16),id.ToByteArray());
        return result;
    }

    private static byte[] Open(byte[] key, byte[] data, Guid id)
    {
        if (data.Length is < 28 or > 32768) throw new InvalidDataException();
        var result = new byte[data.Length - 28];
        using var cipher = new AesGcm(key,16);
        cipher.Decrypt(data.AsSpan(0,12),data.AsSpan(28),data.AsSpan(12,16),result,id.ToByteArray());
        return result;
    }

    private void Write(Envelope next, bool replace)
    {
        Directory.CreateDirectory(directory);
        var temp = path + "." + Guid.NewGuid();
        try
        {
            var bytes = protect(JsonSerializer.SerializeToUtf8Bytes(next));
            if (bytes.Length > 16*1024*1024) throw new InvalidDataException();
            using (var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temp,path,replace);
            envelope = next;
        }
        finally { File.Delete(temp); }
    }

    private static byte[] Verify(string password, Envelope data)
    {
        var candidate = Derive(password,data.Salt);
        try
        {
            if (!Open(candidate,data.Entries[Guid.Empty],Guid.Empty).AsSpan().SequenceEqual(Context))
                throw new CryptographicException();
            return candidate;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(candidate);
            throw;
        }
    }

    public byte[]? Suspend()
    {
        lock (gate)
        {
            if (key == null) return null;
            try { return protect(key); }
            finally { Dispose(); }
        }
    }

    public void Resume(byte[] protectedKey)
    {
        lock (gate)
        {
            var candidate = unprotect(protectedKey);
            try
            {
                if (new FileInfo(path).Length > 16*1024*1024) throw new InvalidDataException();
                var data = JsonSerializer.Deserialize<Envelope>(unprotect(File.ReadAllBytes(path))) ?? throw new InvalidDataException();
                if (!Open(candidate,data.Entries[Guid.Empty],Guid.Empty).AsSpan().SequenceEqual(Context))
                    throw new CryptographicException();
                Dispose();
                key = candidate.ToArray();
                envelope = data;
            }
            finally { CryptographicOperations.ZeroMemory(candidate); }
        }
    }

    public void Unlock(string password)
    {
        lock (gate)
        {
            if (new FileInfo(path).Length > 16*1024*1024) throw new InvalidDataException();
            var data = JsonSerializer.Deserialize<Envelope>(unprotect(File.ReadAllBytes(path))) ?? throw new InvalidDataException();
            var verified = Verify(password,data);
            Dispose();
            key = verified;
            envelope = data;
        }
    }

    public void Configure(string current, string password)
    {
        if (password.Length < 12 || string.IsNullOrWhiteSpace(password)) throw new InvalidDataException();
        lock (gate)
        {
            bool replace = Configured;
            if (replace)
            {
                if (envelope == null || key == null) throw new UnauthorizedAccessException();
                CryptographicOperations.ZeroMemory(Verify(current,envelope));
            }
            var salt = RandomNumberGenerator.GetBytes(32);
            var candidate = Derive(password,salt);
            try
            {
                Dictionary<Guid,byte[]> entries = new() { [Guid.Empty] = Seal(candidate,Context,Guid.Empty) };
                if (replace)
                    foreach (var (id,blob) in envelope!.Entries)
                    {
                        if (id == Guid.Empty) continue;
                        var raw = Open(key!,blob,id);
                        try { entries[id] = Seal(candidate,raw,id); }
                        finally { CryptographicOperations.ZeroMemory(raw); }
                    }
                Dictionary<Guid,byte[]> sudo = new();
                if (replace && envelope!.Sudo != null)
                    foreach (var (id,blob) in envelope.Sudo)
                    {
                        var raw = Open(key!,blob,id);
                        try { sudo[id] = Seal(candidate,raw,id); }
                        finally { CryptographicOperations.ZeroMemory(raw); }
                    }
                Write(new(salt,entries,sudo),replace);
                if (key != null) CryptographicOperations.ZeroMemory(key);
                key = candidate;
            }
            catch
            {
                CryptographicOperations.ZeroMemory(candidate);
                throw;
            }
        }
    }

    private static byte[] Binding(Profile p,string? hostKey)
    {
        var profile = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
            p.Id, p.Endpoint, p.User, p.Auth, p.KeyId, p.KeyPath, Rdp = p.Rdp != null, p.Rdp?.Domain, p.Rdp?.Gateway
        }));
        if (hostKey == null || p.Rdp != null || p.Auth != "password") return profile;
        return SHA256.HashData([..profile,..Encoding.UTF8.GetBytes(hostKey)]);
    }

    public void Save(Profile profile,string secret,string? hostKey = null)
    {
        lock (gate)
        {
            if (key == null || envelope == null) throw new UnauthorizedAccessException();
            // VNC passwords are typed for each connection and never kept.
            if (profile.Id == Guid.Empty || secret.Length is 0 or > 1024 || profile.LocalShell || profile.Vnc != null ||
                profile.Auth is not ("password" or "key" or "managed")) throw new InvalidDataException();
            var raw = new byte[32 + Encoding.UTF8.GetByteCount(secret)];
            try
            {
                Binding(profile,hostKey).CopyTo(raw,0);
                Encoding.UTF8.GetBytes(secret,raw.AsSpan(32));
                Write(envelope with {Entries = new(envelope.Entries) { [profile.Id] = Seal(key,raw,profile.Id) }},true);
            }
            finally { CryptographicOperations.ZeroMemory(raw); }
        }
    }

    public string? Read(Profile profile,string? hostKey = null)
    {
        lock (gate)
        {
            if (profile.LocalShell || profile.Id == Guid.Empty || key == null || envelope == null ||
                !envelope.Entries.TryGetValue(profile.Id,out var blob)) return null;
            var raw = Open(key,blob,profile.Id);
            try { return raw.Length >= 32 && CryptographicOperations.FixedTimeEquals(raw.AsSpan(0,32),Binding(profile,hostKey)) ? Encoding.UTF8.GetString(raw,32,raw.Length-32) : null; }
            finally { CryptographicOperations.ZeroMemory(raw); }
        }
    }

    public Guid[] Saved()
    {
        lock (gate) return envelope?.Entries.Keys.Where(id => id != Guid.Empty).ToArray() ?? [];
    }

    private static byte[] SudoBinding(Profile profile,string pin)
    {
        if (profile.Id == Guid.Empty || profile.Legacy || profile.LocalShell || profile.RemoteScreen ||
            string.IsNullOrWhiteSpace(pin)) throw new InvalidDataException();
        return SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            // Keep the HostDesk-era purpose so saved sudo passwords stay bound to their profiles.
            Purpose="HostDesk sudo", profile.Id, profile.Endpoint, profile.User, profile.Via, pin
        }));
    }

    public void SaveSudo(Profile profile,string pin,byte[] secret)
    {
        lock (gate)
        {
            if (key == null || envelope == null) throw new UnauthorizedAccessException();
            if (secret.Length is 0 or > 1024 || secret.Any(b => b is 0 or 10 or 13)) throw new InvalidDataException();
            byte[] raw = [..SudoBinding(profile,pin),..secret];
            try
            {
                var sudo = new Dictionary<Guid,byte[]>(envelope.Sudo ?? []) { [profile.Id] = Seal(key,raw,profile.Id) };
                Write(envelope with {Sudo=sudo},true);
            }
            finally { CryptographicOperations.ZeroMemory(raw); }
        }
    }

    public byte[]? ReadSudo(Profile profile,string pin)
    {
        lock (gate)
        {
            if (key == null || envelope?.Sudo == null || !envelope.Sudo.TryGetValue(profile.Id,out var blob)) return null;
            var raw = Open(key,blob,profile.Id);
            try { return CryptographicOperations.FixedTimeEquals(raw.AsSpan(0,32),SudoBinding(profile,pin)) ? raw[32..] : null; }
            finally { CryptographicOperations.ZeroMemory(raw); }
        }
    }

    public Guid[] SavedSudo()
    {
        lock (gate) return envelope?.Sudo?.Keys.ToArray() ?? [];
    }

    public void Remove(Guid id,bool sudoOnly = false,bool loginOnly = false)
    {
        lock (gate)
        {
            if (envelope == null || id == Guid.Empty) return;
            var entries = new Dictionary<Guid,byte[]>(envelope.Entries);
            var sudo = new Dictionary<Guid,byte[]>(envelope.Sudo ?? []);
            var removed = !loginOnly && sudo.Remove(id);
            if (!sudoOnly) removed |= entries.Remove(id);
            if (removed) Write(envelope with {Entries=entries,Sudo=sudo},true);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (key != null) CryptographicOperations.ZeroMemory(key);
            key = null;
            envelope = null;
        }
    }
}
