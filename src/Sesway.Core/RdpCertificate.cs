using System.Buffers.Binary;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Sesway.Core;

public sealed record RdpCertificate(string Sha256, string Name, string Issuer, DateTimeOffset NotBefore,
    DateTimeOffset NotAfter, bool NameMismatch, bool ChainError)
{
    public bool Current => DateTimeOffset.UtcNow >= NotBefore && DateTimeOffset.UtcNow <= NotAfter;
    public bool Trusted => Current && !NameMismatch && !ChainError;

    // Direct RDP only. This short, separate TLS conversation never enters CredSSP.
    // The real Windows client must still authenticate its own connection.
    public static async Task<RdpCertificate?> Inspect(Profile profile,CancellationToken token)
    {
        profile.Validate();
        if (profile.Rdp is not { Gateway: "", External:false }) throw new InvalidOperationException();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(Math.Min(profile.Timeout,8)));
        var ct = deadline.Token;
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(profile.Host,profile.Port,ct).ConfigureAwait(false);
            var stream = client.GetStream();
            // TPKT, X.224 Connection Request, RDP_NEG_REQ (TLS | HYBRID | HYBRID_EX).
            byte[] request = [3,0,0,19,14,0xe0,0,0,0,0,0,1,0,8,0,11,0,0,0];
            await stream.WriteAsync(request,ct).ConfigureAwait(false);
            var reply = new byte[19];
            await stream.ReadExactlyAsync(reply.AsMemory(0,4),ct).ConfigureAwait(false);
            if (reply[0]!=3 || reply[1]!=0 || BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(2))!=19)
                return null;
            await stream.ReadExactlyAsync(reply.AsMemory(4),ct).ConfigureAwait(false);
            if (reply[4]!=14 || reply[5]!=0xd0 || reply[11]!=2 || reply[13]!=8 || reply[14]!=0 ||
                BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(15)) is not (1 or 2 or 8)) return null;

            RdpCertificate? presented = null;
            using var tls = new SslStream(stream,false,(_,cert,_,errors) =>
            {
                if (cert is not X509Certificate2 leaf || errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
                    return false;
                presented = new(leaf.GetCertHashString(HashAlgorithmName.SHA256),
                    leaf.GetNameInfo(X509NameType.DnsName,false),leaf.GetNameInfo(X509NameType.SimpleName,true),
                    leaf.NotBefore,leaf.NotAfter,errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch),
                    errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors));
                // Inspect even self-signed certificates. No application data is sent.
                return true;
            });
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = profile.Host,
                AllowTlsResume = false,
                CertificateChainPolicy = new X509ChainPolicy
                {
                    DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck,
                    ApplicationPolicy = { new Oid("1.3.6.1.5.5.7.3.1") }
                }
            },ct).ConfigureAwait(false);
            // Let the peer finish the close handshake. Closing a socket while
            // Schannel is still sending TLS tickets can otherwise send TCP RST.
            using var closing = CancellationTokenSource.CreateLinkedTokenSource(ct);
            closing.CancelAfter(TimeSpan.FromMilliseconds(500));
            try
            {
                await tls.ShutdownAsync().WaitAsync(closing.Token).ConfigureAwait(false);
                await tls.ReadAsync(new byte[1],closing.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                // The authenticated TLS handshake is complete. Peers sometimes
                // drop the transport instead of sending a reciprocal close_notify.
            }
            token.ThrowIfCancellationRequested();
            return presented;
        }
        catch (Exception ex) when (ex is IOException or AuthenticationException or SocketException or OperationCanceledException or CryptographicException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    // Direct RDP only. Offers TLS without CredSSP and reads the server's answer, nothing more.
    // True only when the server says it accepts nothing but Network Level Authentication
    // (GNOME Remote Desktop always does): its own sign-in screen can then never be reached.
    // Any other answer or error is false, so the caller keeps its usual path.
    public static async Task<bool> RequiresNla(Profile profile,CancellationToken token)
    {
        profile.Validate();
        if (profile.Rdp is not { Gateway: "", External:false }) throw new InvalidOperationException();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(Math.Min(profile.Timeout,8)));
        var ct = deadline.Token;
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(profile.Host,profile.Port,ct).ConfigureAwait(false);
            var stream = client.GetStream();
            // TPKT, X.224 Connection Request, RDP_NEG_REQ (TLS only).
            byte[] request = [3,0,0,19,14,0xe0,0,0,0,0,0,1,0,8,0,1,0,0,0];
            await stream.WriteAsync(request,ct).ConfigureAwait(false);
            var reply = new byte[19];
            await stream.ReadExactlyAsync(reply,ct).ConfigureAwait(false);
            // RDP_NEG_FAILURE: HYBRID_REQUIRED_BY_SERVER (5) or SSL_WITH_USER_AUTH_REQUIRED_BY_SERVER (6).
            return reply[0]==3 && reply[1]==0 && BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(2))==19
                && reply[4]==14 && reply[5]==0xd0 && reply[11]==3 && reply[13]==8 && reply[14]==0
                && BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(15)) is 5 or 6;
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return false;
        }
    }
}
