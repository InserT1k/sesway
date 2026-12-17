using System.Buffers.Binary;
using System.Text;

namespace HostDesk.Ssh;

public static class AuthorizedKey
{
    public static string InstallCommand(string publicKey)
    {
        var fields = publicKey.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 2 || fields[1].Length > 2048 ||
            fields[0] is not ("ssh-rsa" or "ssh-ed25519" or "ecdsa-sha2-nistp256" or "ecdsa-sha2-nistp384" or "ecdsa-sha2-nistp521"))
            throw new InvalidDataException();
        var blob = Convert.FromBase64String(fields[1]);
        var type = Encoding.ASCII.GetBytes(fields[0]);
        if (blob.Length < 4 + type.Length || BinaryPrimitives.ReadInt32BigEndian(blob) != type.Length ||
            !blob.AsSpan(4,type.Length).SequenceEqual(type))
            throw new InvalidDataException();

        // Only a canonical, public key line can enter the fixed POSIX command.
        var line = fields[0] + " " + Convert.ToBase64String(blob);
        return "umask 077; " +
            "test -n \"$HOME\" && cd \"$HOME\" && test ! -L .ssh && mkdir -p .ssh && " +
            "test ! -L .ssh/authorized_keys && touch .ssh/authorized_keys && " +
            $"(grep -Fqx -- '{line}' .ssh/authorized_keys || printf '\\n%s\\n' '{line}' >> .ssh/authorized_keys)";
    }
}
