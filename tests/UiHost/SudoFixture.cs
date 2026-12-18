using HostDesk.Core;
using HostDesk.Ssh;
using Renci.SshNet;
using Session = HostDesk.Ssh.Session;

internal static class SudoFixture
{
    public static async Task Verify(string pin)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(65));
        var token = timeout.Token;
        var profile = new Profile("QA","127.0.0.1","operator",2222,"key");
        using var file = new PrivateKeyFile("client");
        using var auth = new PrivateKeyAuthenticationMethod(profile.User,file);
        using var session = await Session.Open(profile,auth,key => key.Sha256 == pin,90,24,token);
        using var privileges = new Privileges();
        var prompts = 0;
        Task<SudoAnswer> Ask(CancellationToken ct)
        {
            prompts++;
            return Task.FromResult(new SudoAnswer(File.ReadAllBytes("credential"),true));
        }
        Task<ServerResult> Run(ServerRequest request) =>
            privileges.Execute(session,profile,request,Ask,_ => throw new Exception("Unexpected save"),token);
        async Task Metrics()
        {
            var snapshot = await session.Execute(ServerPlan.Build(new("metrics")),token);
            if (!snapshot.Text.Contains("cpu ") || !snapshot.Text.Contains("mem ") || !snapshot.Text.Contains("disk "))
                throw new IOException("Incomplete user metrics");
        }
        await Metrics();
        await Run(new("sudoProbe"));
        await Metrics();
        if (!privileges.Active || prompts != 1) throw new Exception("Missing grant");
        if (!(await Run(new("linuxProcesses"))).Text.Contains("sshd") || prompts != 1)
            throw new Exception("NOPASSWD process list");
        var result = await Run(new("sudoRead",Name:"/etc/hostdesk.conf"));
        if (!result.Text.Contains("value=1") || prompts != 1) throw new Exception("File read");
        var revision = System.Text.Json.JsonDocument.Parse(result.Text).RootElement.GetProperty("revision").GetString()!;
        var write = await Run(new("sudoWrite",Name:"/etc/hostdesk.conf",Value:"value=2",Revision:revision));
        if (!write.Text.Contains("value=2")) throw new Exception("File write");
        async Task<System.Text.Json.JsonElement> DataFile()
        {
            var list = await Run(new("sudoList",Name:"/srv/qa"));
            return System.Text.Json.JsonDocument.Parse(list.Text).RootElement.EnumerateArray().Single();
        }
        var entry = await DataFile();
        var change = new ServerRequest("sudoMode",Name:"/srv/qa/data.txt",
            Value:"{\"uid\":0,\"gid\":100,\"mode\":\"640\"}",Revision:entry.GetProperty("revision").GetString()!);
        await Run(change);
        if ((await DataFile()).GetProperty("mode").GetString() != "640") throw new Exception("Mode");
        try { await Run(change); throw new Exception("Stale revision accepted"); }
        catch (ServerError e) when (e.Message=="sudoUnsafe") { }
        privileges.Revoke();
        if (privileges.Active) throw new Exception("Revoke");
        profile = profile with { Sudo="nopass" };
        try { await Run(new("sudoProbe")); throw new Exception("Unexpected cached sudo timestamp"); }
        catch (ServerError e) when (e.Message=="linuxPrivilege") { }
        profile = profile with { Sudo="auto" };
        try { await Run(new("linuxService",Name:"test.service",Value:"stop")); throw new Exception("sudoers bypass"); }
        catch (ServerError e) when (e.Message=="linuxPrivilege") { }
        try
        {
            await privileges.Execute(session,profile,new("sudoProbe"),
                _ => Task.FromResult(new SudoAnswer(Guid.NewGuid().ToByteArray().Select(b => (byte)(65+b%26)).ToArray(),true)),
                _ => throw new Exception("Unexpected save"),token);
            throw new Exception("Bad credential accepted");
        }
        catch (ServerError e) when (e.Message=="sudoRejected") { }
        Console.WriteLine("PASS user metrics, sudo password and NOPASSWD, rejection, no timestamp reuse, config and mode changes, sudoers denial");
    }
}
