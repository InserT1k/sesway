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
    public async Task WebsiteCheckReportsRedirectWithoutFollowingIt()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var server = new TcpListener(IPAddress.Loopback,0);
        server.Start();
        var address = "http://127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port+"/";
        var result = Checks.Run("web",address,80,"","",null,limit.Token);
        using var client = await server.AcceptTcpClientAsync(limit.Token);
        var stream = client.GetStream();
        await stream.ReadExactlyAsync(new byte[4],limit.Token);
        await stream.WriteAsync("HTTP/1.1 302 Found\r\nLocation: /again\r\nContent-Length: 0\r\n\r\n"u8.ToArray(),limit.Token);
        Assert.Equal("HTTP 302",(await result).Text);
        Assert.False(server.Pending());
    }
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
    public async Task DnsRecordIncludesTtlAndExplicitResolver()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var resolver = new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        var address = resolver.Client.LocalEndPoint!.ToString();
        var check = Checks.Run("dns","fixture.example.test",53,"","",null,limit.Token,
            new CheckOptions(DnsType:"A",Resolver:address));
        var request = await resolver.ReceiveAsync(limit.Token);
        var query = request.Buffer;
        int end = 12;
        while (query[end] != 0) end += query[end] + 1;
        end += 5;
        // Echo the question and return one compressed A answer with a 120-second TTL.
        byte[] header = [query[0],query[1],0x81,0x80,0,1,0,1,0,0,0,0];
        byte[] answer = [0xc0,0x0c,0,1,0,1,0,0,0,120,0,4,192,0,2,11];
        byte[] response = [.. header, .. query[12..end], .. answer];
        await resolver.SendAsync(response,request.RemoteEndPoint,limit.Token);
        var result = await check;
        Assert.Equal("success",result.Status);
        Assert.Contains("127.0.0.1",result.Text);
        Assert.Contains("192.0.2.11",result.Text);
        Assert.Contains("120",result.Text);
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
