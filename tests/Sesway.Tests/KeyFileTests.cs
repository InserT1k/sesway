using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;
using Sesway.Ssh;
using Xunit;

namespace Sesway.Tests;

public class KeyFileTests
{
    // An OpenSSH private key file whose public part names the given key type. The encrypted
    // part is random bytes: Check only reads what OpenSSH leaves in the clear.
    private static byte[] OpenSsh(string type)
    {
        var data = new MemoryStream();
        void Bytes(byte[] value)
        {
            var length = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(length,(uint)value.Length);
            data.Write(length);
            data.Write(value);
        }
        data.Write("openssh-key-v1\0"u8);
        Bytes("aes256-ctr"u8.ToArray());
        Bytes("bcrypt"u8.ToArray());
        Bytes(RandomNumberGenerator.GetBytes(24));
        data.Write([0,0,0,1]);
        var blob = new MemoryStream();
        var name = Encoding.ASCII.GetBytes(type);
        blob.Write([0,0,0,(byte)name.Length]);
        blob.Write(name);
        blob.Write(RandomNumberGenerator.GetBytes(36));
        Bytes(blob.ToArray());
        Bytes(RandomNumberGenerator.GetBytes(144));
        var base64 = Convert.ToBase64String(data.ToArray());
        var lines = Enumerable.Range(0,(base64.Length + 69) / 70).Select(i => base64.Substring(i * 70,Math.Min(70,base64.Length - i * 70)));
        return Encoding.ASCII.GetBytes("-----BEGIN OPENSSH PRIVATE KEY-----\n" + string.Join('\n',lines) + "\n-----END OPENSSH PRIVATE KEY-----\n");
    }

    [Theory]
    [InlineData("ssh-ed25519")]
    [InlineData("ssh-rsa")]
    [InlineData("ecdsa-sha2-nistp384")]
    public void SupportedKeyTypesPassTheCheck(string type) => KeyFile.Check(OpenSsh(type));

    [Theory]
    [InlineData("ssh-dss")]
    [InlineData("sk-ssh-ed25519@openssh.com")]
    [InlineData("sk-ecdsa-sha2-nistp256@openssh.com")]
    public void UnsupportedKeyTypesFailBeforeAnyPassphrase(string type) =>
        Assert.Throws<KeyTypeException>(() => KeyFile.Check(OpenSsh(type)));

    [Fact]
    public void OtherFormatsAreRecognised()
    {
        Assert.Throws<KeyTypeException>(() => KeyFile.Check("-----BEGIN DSA PRIVATE KEY-----\nAAAA\n"u8.ToArray()));
        Assert.Throws<KeyTypeException>(() => KeyFile.Check("PuTTY-User-Key-File-3: ssh-dss\nEncryption: none\n"u8.ToArray()));
        KeyFile.Check("PuTTY-User-Key-File-3: ssh-ed25519\nEncryption: aes256-cbc\n"u8.ToArray());
        KeyFile.Check("-----BEGIN ENCRYPTED PRIVATE KEY-----\nAAAA\n"u8.ToArray());
        foreach (var publicKey in new[] { "ssh-ed25519 AAAAC3Nza fixture\n", "\uFEFFecdsa-sha2-nistp256 AAAA\n",
            "sk-ssh-ed25519@openssh.com AAAA\n", "---- BEGIN SSH2 PUBLIC KEY ----\n" })
            Assert.Equal("keyPublic",Assert.Throws<IOException>(() => KeyFile.Check(Encoding.UTF8.GetBytes(publicKey))).Message);
    }

    [Fact]
    public void WrongPassphraseIsToldApartFromAnUnusableKey()
    {
        // How SSH.NET and BouncyCastle fail for encrypted keys opened with no or a wrong passphrase.
        Exception[] wrong = [new SshException("The random check bytes of the OpenSSH key do not match (1 <-> 2)."),
            new SshException("MAC verification failed for PuTTY key file"), new CryptographicException("Padding is invalid"),
            new Org.BouncyCastle.Crypto.InvalidCipherTextException("pad block corrupted")];
        foreach (var error in wrong)
        {
            Assert.Null(KeyFile.Open(_ => throw error,"x"));
            if (error is not SshException) Assert.True(KeyFile.Encrypted(_ => throw error));
        }
        Assert.True(KeyFile.Encrypted(_ => throw new SshPassPhraseNullOrEmptyException("empty")));
        Assert.Equal("keyFailed",Assert.Throws<IOException>(() => KeyFile.Encrypted(_ => throw new SshException("Invalid private key file."))).Message);
        foreach (var unusable in new Exception[] { new SshException("OpenSSH key type 'ssh-dss' is not supported."),
            new NotSupportedException("Key 'DSA PRIVATE KEY' is not supported.") })
        {
            Assert.Throws<KeyTypeException>(() => KeyFile.Encrypted(_ => throw unusable));
            Assert.Throws<KeyTypeException>(() => KeyFile.Open(_ => throw unusable,"x"));
        }
        Assert.Throws<OperationCanceledException>(() => KeyFile.Open(_ => throw new OperationCanceledException(),"x"));
    }

    [Fact]
    public void VaultImportRefusesAPublicKey()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var vault = new KeyVault(Path.Combine(folder,"Keys"),b => b,b => b);
            var path = Path.Combine(folder,"key.pub");
            File.WriteAllText(path,"ssh-ed25519 AAAAC3Nza fixture\n");
            Assert.Equal("keyPublic",Assert.Throws<IOException>(() => vault.Import(path,"key","")).Message);
        }
        finally { Directory.Delete(folder,true); }
    }

    private sealed class Algorithms(params string[] names) : IPrivateKeySource
    {
        public IReadOnlyCollection<Renci.SshNet.Security.HostAlgorithm> HostKeyAlgorithms { get; } =
            names.Select(n => (Renci.SshNet.Security.HostAlgorithm)new Named(n)).ToArray();
    }

    private sealed class Named(string name) : Renci.SshNet.Security.HostAlgorithm(name)
    {
        public override byte[] Data => [];
        public override byte[] Sign(byte[] data) => throw new NotSupportedException();
        public override bool VerifySignature(byte[] data, byte[] signature) => false;
    }

    [Fact]
    public void RsaKeysSignOnlyWithSha2UnlessTheProfileIsLegacy()
    {
        var rsa = new Algorithms("rsa-sha2-512","rsa-sha2-256","ssh-rsa");
        Assert.Equal(["rsa-sha2-512","rsa-sha2-256"],new OfferedKey(rsa,false).HostKeyAlgorithms.Select(a => a.Name));
        Assert.Equal(3,new OfferedKey(rsa,true).HostKeyAlgorithms.Count);
        Assert.Equal(["ssh-ed25519"],new OfferedKey(new Algorithms("ssh-ed25519"),false).HostKeyAlgorithms.Select(a => a.Name));
    }
}
