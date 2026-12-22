using System.Text.Json;
using Sesway.App;
using Sesway.Core;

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
    public WslCatalog WslList() => Environment.GetEnvironmentVariable("SESWAY_TEST_WSL") == "empty"
        ? new(true,[],"") : new(true,["Debian","Ubuntu-24.04"],"Ubuntu-24.04");
    public PasswordSafe Passwords { get; } = new(folder, bytes => bytes, bytes => bytes);
    public Task<string> Resources() => Task.FromResult("cpu 10 5\ncpu 110 80\nmem 8192 4096\ndisk 100 60 60% C:\n");
    public string OpenFile() => Path.Combine(folder, "payload.bin");
    public string SaveFile(string name) => Path.Combine(folder, "received.bin");
    public string ReadClipboard() => "line1\nline2";
    public Sesway.Ssh.ITerminal StartShell(Profile profile, uint cols, uint rows) =>
        profile.Wsl != null ? new TestWsl(profile.Wsl) : throw new NotSupportedException();
    private int inspections;
    private readonly Dictionary<string,string> windowsTrust = [];
    public void TrustRdp(string host,string sha256) => windowsTrust[host] = sha256;
    public void ForgetRdp(string host,string sha256)
    {
        if (windowsTrust.GetValueOrDefault(host) == sha256) windowsTrust.Remove(host);
    }
    public Task<RdpCertificate?> InspectRdp(Profile profile,CancellationToken token)
    {
        var attempt = profile.Name == "private-lab" ? ++inspections : 0;
        var date = DateTimeOffset.UtcNow;
        return Task.FromResult<RdpCertificate?>(new(new string(attempt >= 5 ? 'B' : 'A',64),
            "desktop.example.test","Local fixture",date.AddDays(-1),date.AddDays(1),attempt > 1,attempt > 1));
    }

    public Task<bool> RdpRequiresNla(Profile profile,CancellationToken token) => Task.FromResult(false);

    public async Task Embed(string id,Profile profile,RdpCredential credential, Action connected,CancellationToken token,
        Func<Task> loggedIn,Action<string> phase)
    {
        // After the first, trusted inspection the fixture presents a private certificate. Sesway must
        // hand exactly that certificate to the Windows client and refuse any Windows warning itself.
        if (profile.Name == "private-lab" && (inspections == 1 ? !credential.Remember :
            credential.AuthenticationLevel != 2 || !credential.Guarded || credential.Remember || windowsTrust.GetValueOrDefault(profile.Host) != new string('A',64)))
            throw new InvalidOperationException();
        if (profile.Name == "private-lab" || profile.Name == "desktop-lab" && !credential.Remember)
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
    public string Downloads => Path.Combine(folder,"downloads");
    // The page is told nothing; the test reads what was opened or shown here.
    public void Reveal(string path) => File.AppendAllText(Path.Combine(folder,"shown.txt"),"reveal "+path+"\n");
    public void Launch(string path) => File.AppendAllText(Path.Combine(folder,"shown.txt"),"launch "+path+"\n");
}

internal sealed class TestWsl(WslOptions options) : Sesway.Ssh.ITerminal
{
    public string Algorithms => "test-wsl";
    public Sesway.Ssh.RemoteFiles? Files => null;
    public async Task Read(Func<byte[],Task> receive,CancellationToken token)
    {
        await receive(System.Text.Encoding.UTF8.GetBytes(string.Join('|',options.Arguments()) + "\r\n$ "));
        await Task.Delay(Timeout.Infinite,token);
    }
    public Task<Sesway.Ssh.ServerResult> Execute(Sesway.Ssh.ServerPlan plan,CancellationToken token) =>
        plan.Command == Sesway.Ssh.ServerPlan.Snapshot
        ? Task.FromResult(new Sesway.Ssh.ServerResult("cpu 100 80\nmem 5000 3000\ncpu 200 130\n",false))
        : throw new NotSupportedException();
    public void Dispose() { }
    public void Write(string text) { }
    public void Resize(uint columns,uint rows) { }
}
