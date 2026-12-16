using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Security;

namespace HostDesk.Ssh;

// OpenSSH agent protocol. Only list identities and request signatures on the local pipe.
public sealed class AgentKeys : IPrivateKeySource, IDisposable
{
    private readonly Stream pipe;
    private readonly CancellationToken lifetime;
    public IReadOnlyCollection<HostAlgorithm> HostKeyAlgorithms { get; }

    public static async Task<AgentKeys> Open(CancellationToken token)
    {
        var stream = new NamedPipeClientStream(".", "openssh-ssh-agent", PipeDirection.InOut,
            PipeOptions.Asynchronous, System.Security.Principal.TokenImpersonationLevel.Identification);
        try
        {
            await stream.ConnectAsync(3000,token);
            return new AgentKeys(stream,token);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public AgentKeys(Stream pipe, CancellationToken token)
    {
        this.pipe = pipe;
        lifetime = token;
        using var response = Request([11],12);
        var count = ReadInt(response);
        if (count > 256) throw new InvalidDataException();
        List<HostAlgorithm> keys = [];
        for (int i = 0; i < count; i++)
        {
            var blob = ReadField(response);
            ReadField(response); // Ignore untrusted comments.
            using var identity = new MemoryStream(blob);
            var algorithm = Encoding.ASCII.GetString(ReadField(identity));
            if (algorithm == "ssh-rsa")
            {
                keys.Add(new Identity(this, "rsa-sha2-512",blob,4));
                keys.Add(new Identity(this, "rsa-sha2-256",blob,2));
            }
            else if (algorithm is "ssh-ed25519" or "ecdsa-sha2-nistp256" or "ecdsa-sha2-nistp384" or "ecdsa-sha2-nistp521")
                keys.Add(new Identity(this,algorithm,blob,0));
        }
        if (keys.Count == 0) throw new InvalidOperationException("agent");
        HostKeyAlgorithms = keys;
    }

    private static int ReadInt(Stream source)
    {
        Span<byte> bytes = stackalloc byte[4];
        source.ReadExactly(bytes);
        var size = BinaryPrimitives.ReadInt32BigEndian(bytes);
        return size is >= 0 and <= 262144 ? size : throw new InvalidDataException();
    }

    private static byte[] ReadField(Stream source)
    {
        var bytes = new byte[ReadInt(source)];
        source.ReadExactly(bytes);
        return bytes;
    }

    private static void Number(Stream output, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes,value);
        output.Write(bytes);
    }

    private MemoryStream Request(byte[] data, int expected)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        using var frame = new MemoryStream();
        Number(frame,data.Length);
        frame.Write(data);
        pipe.WriteAsync(frame.ToArray(), deadline.Token).AsTask().GetAwaiter().GetResult();
        var header = new byte[4];
        pipe.ReadExactlyAsync(header,deadline.Token).AsTask().GetAwaiter().GetResult();
        var response = new byte[ReadInt(new MemoryStream(header))];
        pipe.ReadExactlyAsync(response,deadline.Token).AsTask().GetAwaiter().GetResult();
        if (response.Length == 0 || response[0] != expected) throw new InvalidOperationException("agent");
        return new MemoryStream(response,1,response.Length-1,false);
    }

    private sealed class Identity(AgentKeys agent,string algorithm,byte[] blob,int flags) : HostAlgorithm(algorithm)
    {
        public override byte[] Data => blob;
        public override bool VerifySignature(byte[] data,byte[] signature) => throw new NotSupportedException();

        public override byte[] Sign(byte[] data)
        {
            using var request = new MemoryStream();
            request.WriteByte(13);
            Number(request,blob.Length);
            request.Write(blob);
            Number(request,data.Length);
            request.Write(data);
            Number(request,flags);
            using var response = agent.Request(request.ToArray(),14);
            return ReadField(response);
        }
    }

    public void Dispose() => pipe.Dispose();
}
