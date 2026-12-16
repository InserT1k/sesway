using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using HostDesk.Tools;
using Xunit;

namespace HostDesk.Tests;

public sealed class NetworkTests
{
    [Fact]
    public async Task ResolvesLoopbackAndConnectsOnlyToSelectedPort()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var dns = await Checks.Run("dns","localhost",port,"","",null,limit.Token);
        Assert.Contains("127.0.0.1",dns.Text);
        var tcp = await Checks.Run("tcp","127.0.0.1",port,"","",null,limit.Token);
        Assert.Equal("open",tcp.Status);
        using var accepted = await listener.AcceptTcpClientAsync(limit.Token);
        listener.Stop();
        var refused = await Checks.Run("tcp","127.0.0.1",port,"","",null,limit.Token);
        Assert.Equal("refused",refused.Status);
    }

    [Fact]
    public async Task ReportsUntrustedLocalCertificateWithoutAcceptingIt()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=fixture.example.test",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddDays(1));
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        // Schannel needs an imported key container for server credentials.
        using var cert = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx),(string?)null);
        var check = Checks.Run("tls","127.0.0.1",port,"","",null,limit.Token);
        using var client = await listener.AcceptTcpClientAsync(limit.Token);
        await using var tls = new SslStream(client.GetStream());
        try
        {
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = cert, EnabledSslProtocols = SslProtocols.Tls12 },limit.Token);
        }
        catch (Exception e) when (e is AuthenticationException or IOException)
        {
            // The client can terminate the handshake on an untrusted chain.
        }
        await tls.DisposeAsync();
        client.Close();
        var result = await check;
        Assert.Equal("notTrusted",result.Status);
        Assert.Contains("fixture.example.test",result.Text);
        Assert.Contains("BEGIN CERTIFICATE",result.Text);
    }
}
