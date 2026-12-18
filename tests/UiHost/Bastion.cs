using HostDesk.Core;
using HostDesk.Ssh;
using Renci.SshNet;
using Session = HostDesk.Ssh.Session;

internal static class Bastion
{
    public static async Task Verify(string gatewayPin,string serverPin)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var profile = new Profile("QA","127.0.0.1","root",2222,"key");
        using var file = new PrivateKeyFile("client");
        using var a = new PrivateKeyAuthenticationMethod("root",file);
        using var b = new PrivateKeyAuthenticationMethod("root",file);
        using var outer = await Session.Open(profile,a,key => key.Sha256 == gatewayPin,90,24,token);
        using var inner = await Session.Open(profile with {Host="inside"},b,key => key.Sha256 == serverPin,90,24,token,outer);
        var files = await inner.Files!.List("/",token);
        if (!files.Any(f => f.Name == "fixture")) throw new IOException("SFTP");
        var metrics = await inner.Execute(ServerPlan.Build(new("metrics")),token);
        if (!metrics.Text.Contains("cpu ") || !metrics.Text.Contains("mem ")) throw new IOException("metrics");
        Console.WriteLine("PASS HostDesk SSH via OpenSSH gateway, both keys pinned, SFTP and Linux metrics");
    }
}
