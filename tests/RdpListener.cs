using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Sesway.Tests;

// Loopback-only RDP negotiation. No CredSSP, accounts, credentials or desktop.
internal sealed class RdpListener : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback,0);
    private readonly RSA key = RSA.Create(2048);
    private readonly X509Certificate2 certificate;
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
    public string Digest => certificate.GetCertHashString(HashAlgorithmName.SHA256);
    public string Sha1 => certificate.Thumbprint;
    public X509Certificate2 Certificate => certificate;

    // Serve the same certificate as another fixture on a fresh port.
    public RdpListener(RdpListener same)
    {
        key = RSA.Create(2048);
        certificate = X509CertificateLoader.LoadPkcs12(same.certificate.Export(X509ContentType.Pkcs12),null,X509KeyStorageFlags.UserKeySet);
        listener.Start();
    }

    public RdpListener()
    {
        var request = new CertificateRequest("CN=desktop.example.test",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("desktop.example.test");
        request.CertificateExtensions.Add(names.Build());
        // Schannel needs a key container when acting as the TLS server. The
        // temporary user key is deleted on disposal, never installed as a root.
        using var leaf = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(1));
        var pfx = leaf.Export(X509ContentType.Pkcs12);
        try { certificate = X509CertificateLoader.LoadPkcs12(pfx,null,X509KeyStorageFlags.UserKeySet); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
        listener.Start();
    }

    public async Task<SslStream> Accept(byte protocol,CancellationToken token)
    {
        var socket = await listener.AcceptSocketAsync(token);
        var stream = new NetworkStream(socket,ownsSocket:true);
        var header = new byte[4];
        await stream.ReadExactlyAsync(header,token);
        int length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
        if (header[0]!=3 || header[1]!=0 || length is < 19 or > 4096) throw new InvalidDataException();
        var body = new byte[length-4];
        await stream.ReadExactlyAsync(body,token);
        if (body[1]!=0xe0) throw new InvalidDataException();
        byte[] confirm = [3,0,0,19,14,0xd0,body[4],body[5],0x12,0x34,0,2,0,8,0,protocol,0,0,0];
        await stream.WriteAsync(confirm,token);
        var tls = new SslStream(stream,false);
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate },token);
        return tls;
    }

    public void Dispose()
    {
        listener.Stop();
        certificate.Dispose();
        key.Dispose();
    }
}
