using Sesway.Core;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Sesway.Tests;

public sealed class RdpCertificateTests
{
    private static Profile Profile(int port) => new("RDP","127.0.0.1","fixture",port,Rdp:new());

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(8)]
    public async Task DirectRdpInspectsPrivateCertificateWithoutSendingCredentials(byte protocol)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var server = new RdpListener();
        async Task Respond()
        {
            using var tls = await server.Accept(protocol,timeout.Token);
            Assert.Equal(0,await tls.ReadAsync(new byte[1],timeout.Token));
            await tls.ShutdownAsync();
        }
        var peer = Respond();
        var cert = await RdpCertificate.Inspect(Profile(server.Port),timeout.Token);
        await peer;
        Assert.NotNull(cert);
        Assert.Equal(server.Digest,cert.Sha256);
        Assert.Equal("desktop.example.test",cert.Name);
        Assert.True(cert.NameMismatch);
        Assert.True(cert.ChainError);
        Assert.True(cert.Current);
        Assert.False(cert.Trusted);
    }

    [Fact]
    public async Task NoDirectProbeThroughGatewayOrExternalClient()
    {
        foreach (var settings in new[] {new Rdp(Gateway:"gateway.example.test"),new Rdp(External:true)})
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                RdpCertificate.Inspect(Profile(3389) with { Rdp = settings },default));
    }

    [Fact]
    public async Task CancelAndMalformedPacketsDoNotEstablishTrust()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        var profile = Profile(((IPEndPoint)listener.LocalEndpoint).Port);
        var read = RdpCertificate.Inspect(profile,timeout.Token);
        using var socket = await listener.AcceptTcpClientAsync(timeout.Token);
        await socket.GetStream().WriteAsync(new byte[]{3,0,255,255},timeout.Token);
        Assert.Null(await read);
        var pending = RdpCertificate.Inspect(profile,timeout.Token);
        using var other = await listener.AcceptTcpClientAsync(timeout.Token);
        timeout.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    // GNOME Remote Desktop answers a TLS-only request with HYBRID_REQUIRED_BY_SERVER (5).
    [Theory]
    [InlineData(3,5,true)]
    [InlineData(3,6,true)]
    [InlineData(3,2,false)]
    [InlineData(2,1,false)]
    public async Task DetectsServersThatAcceptOnlyNla(byte type,byte code,bool expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        var probe = RdpCertificate.RequiresNla(Profile(((IPEndPoint)listener.LocalEndpoint).Port),timeout.Token);
        using var socket = await listener.AcceptTcpClientAsync(timeout.Token);
        var stream = socket.GetStream();
        var request = new byte[19];
        await stream.ReadExactlyAsync(request,timeout.Token);
        // TLS only: never offers CredSSP, so no credential can be asked for.
        Assert.Equal(1,request[15]);
        await stream.WriteAsync(new byte[]{3,0,0,19,14,0xd0,0,0,0,0,0,type,0,8,0,code,0,0,0},timeout.Token);
        Assert.Equal(expected,await probe);
    }

    [Fact]
    public async Task NlaProbeFailsOpenAndNeverCrossesGateway()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        var probe = RdpCertificate.RequiresNla(Profile(((IPEndPoint)listener.LocalEndpoint).Port),timeout.Token);
        using (var socket = await listener.AcceptTcpClientAsync(timeout.Token))
            await socket.GetStream().WriteAsync(new byte[]{3,0,255,255},timeout.Token);
        Assert.False(await probe);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RdpCertificate.RequiresNla(Profile(3389) with { Rdp = new Rdp(Gateway:"gateway.example.test") },default));
    }

    [Fact]
    public void PinsPersistOutsideProfileExchangeAndAreScopedToHostAndPort()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var store = new Store(dir.FullName);
            var profile = Profile(3390);
            var pin = new string('A',64);
            var state = store.Update(w => w.Upsert(profile) with {RdpCertificates = new() { [profile.Endpoint] = pin }});
            var next = new Store(dir.FullName);
            next.Load(() => false);
            Assert.Equal(pin,next.Current.RdpCertificates[profile.Endpoint]);
            Assert.False(next.Current.RdpCertificates.ContainsKey(Profile(3389).Endpoint));
            Assert.DoesNotContain(pin,System.Text.Encoding.UTF8.GetString(ProfileExchange.Export(state)));
            Assert.Throws<InvalidDataException>(() => (state with {RdpCertificates = new() { [profile.Endpoint] = "invalid" }}).Validate());
        }
        finally { dir.Delete(true); }
    }
}
