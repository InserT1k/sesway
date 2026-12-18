using System.Text.Json;
using HostDesk.App;
using HostDesk.Core;

if (args is ["--bastion",var gateway,var host]) { await Bastion.Verify(gateway,host); return; }
if (args is ["--sudo",var pin]) { await SudoFixture.Verify(pin); return; }

var store = new Store(args[0]);
store.Load(() => false);
var controller = new Controller(store, args[0], value => Console.WriteLine(JsonSerializer.Serialize(value, Store.Json)), new TestDesktop(args[0]),new Policy());
while (await Console.In.ReadLineAsync() is { } line)
    controller.Receive(JsonSerializer.Deserialize<JsonElement>(line));
await controller.Stop();

internal sealed class TestDesktop(string folder) : IDesktop
{
    public WslCatalog WslList() => Environment.GetEnvironmentVariable("HOSTDESK_TEST_WSL") == "empty"
        ? new(true,[],"") : new(true,["Debian","Ubuntu-24.04"],"Ubuntu-24.04");
    public PasswordSafe Passwords { get; } = new(folder, bytes => bytes, bytes => bytes);
    public Task<string> Resources() => Task.FromResult("cpu 10 5\ncpu 110 80\nmem 8192 4096\ndisk 100 60 60% C:\n");
    public string OpenFile() => Path.Combine(folder, "payload.bin");
    public string SaveFile(string name) => Path.Combine(folder, "received.bin");
    public string ReadClipboard() => "line1\nline2";
    public HostDesk.Ssh.ITerminal StartShell(Profile profile, uint cols, uint rows) =>
        profile.Wsl != null ? new TestWsl(profile.Wsl) : throw new NotSupportedException();
    private int inspections;
    public Task<RdpCertificate?> InspectRdp(Profile profile,CancellationToken token)
    {
        var attempt = profile.Name == "private-lab" ? ++inspections : 0;
        var date = DateTimeOffset.UtcNow;
        return Task.FromResult<RdpCertificate?>(new(new string(attempt >= 5 ? 'B' : 'A',64),
            "desktop.example.test","Local fixture",date.AddDays(-1),date.AddDays(1),attempt > 1,attempt > 1));
    }

    public async Task Embed(string id,Profile profile,RdpCredential credential, Action connected,CancellationToken token,
        Func<Task> loggedIn,Action<string> phase)
    {
        if (profile.Name == "private-lab" && (inspections == 1 ? !credential.Remember :
            credential.AuthenticationLevel != 2 || credential.Remember || credential.Password == Passwords.Read(profile)))
            throw new InvalidOperationException();
        if (profile.Name == "private-lab" || profile.Name == "desktop-lab" && credential.AuthenticationLevel == 2)
        {
            if (profile.Name == "desktop-lab")
            {
                phase("rdpSigningIn");
                await Task.Delay(4500,token);
            }
            connected();
            await loggedIn();
            await Task.Delay(Timeout.Infinite,token);
        }
        phase("rdpOpening");
        await Task.Delay(850,token);
        phase("rdpSigningIn");
        await Task.Delay(1600,token);
        throw new RdpFailure(516,0,"Fixture connection closed");
    }
    public void LaunchRdp(string content) => throw new NotSupportedException();
    public void Copy(string text) { }
}

internal sealed class TestWsl(WslOptions options) : HostDesk.Ssh.ITerminal
{
    public string Algorithms => "test-wsl";
    public HostDesk.Ssh.RemoteFiles? Files => null;
    public async Task Read(Func<byte[],Task> receive,CancellationToken token)
    {
        await receive(System.Text.Encoding.UTF8.GetBytes(string.Join('|',options.Arguments()) + "\r\n$ "));
        await Task.Delay(Timeout.Infinite,token);
    }
    public Task<HostDesk.Ssh.ServerResult> Execute(HostDesk.Ssh.ServerPlan plan,CancellationToken token) =>
        plan.Command == HostDesk.Ssh.ServerPlan.Snapshot
        ? Task.FromResult(new HostDesk.Ssh.ServerResult("cpu 100 80\nmem 5000 3000\ncpu 200 130\n",false))
        : throw new NotSupportedException();
    public void Dispose() { }
    public void Write(string text) { }
    public void Resize(uint columns,uint rows) { }
}
