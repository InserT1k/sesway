using System.Security.Cryptography;
using System.Text.Json;

namespace Sesway.Core;

public static class SettingsBackup
{
    // File format marker from the HostDesk era. Kept so older .hdb backups still restore.
    private static ReadOnlySpan<byte> Magic => "HOSTDESK09"u8;
    public const int Limit = 9 * 1024 * 1024;

    public static byte[] Export(Workspace current,string password)
    {
        current.Validate();
        var data = JsonSerializer.SerializeToUtf8Bytes(current,Store.Json);
        try
        {
            var bytes = new byte[Magic.Length+16+12+16+data.Length];
            Magic.CopyTo(bytes);
            var header = bytes.AsSpan(Magic.Length);
            RandomNumberGenerator.Fill(header[..28]);
            using var aes = Cipher(password,header[..16]);
            aes.Encrypt(header[16..28],data,header[44..],header[28..44],Magic);
            return bytes;
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    public static Workspace Import(byte[] bytes,string password)
    {
        if (bytes.Length > Limit || bytes.Length <= Magic.Length+44 || !bytes.AsSpan().StartsWith(Magic))
            throw new InvalidDataException();
        var header = bytes.AsSpan(Magic.Length);
        var data = new byte[header.Length-44];
        try
        {
            using var aes = Cipher(password,header[..16]);
            aes.Decrypt(header[16..28],header[44..],header[28..44],data,Magic);
            var value = JsonSerializer.Deserialize<Workspace>(data,Store.Json) ?? throw new InvalidDataException();
            value.Validate();
            return value;
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    private static AesGcm Cipher(string password,ReadOnlySpan<byte> salt)
    {
        if (password.Length is < 12 or > 1024 || string.IsNullOrWhiteSpace(password)) throw new InvalidDataException();
        var key = Rfc2898DeriveBytes.Pbkdf2(password,salt,600000,HashAlgorithmName.SHA256,32);
        try { return new AesGcm(key,16); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
