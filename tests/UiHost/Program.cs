using System.Text.Json;
using HostDesk.App;
using HostDesk.Core;

var store = new Store(args[0]);
store.Load(() => false);
var controller = new Controller(store, args[0], value => Console.WriteLine(JsonSerializer.Serialize(value, Store.Json)), new TestDesktop(args[0]),new Policy());
while (await Console.In.ReadLineAsync() is { } line)
    controller.Receive(JsonSerializer.Deserialize<JsonElement>(line));
await controller.Stop();

internal sealed class TestDesktop(string folder) : IDesktop
{
    public PasswordSafe Passwords { get; } = new(folder, bytes => bytes, bytes => bytes);
    public string OpenFile() => Path.Combine(folder, "payload.bin");
    public string SaveFile(string name) => Path.Combine(folder, "received.bin");
    public string ReadClipboard() => "line1\nline2";
    public HostDesk.Ssh.ITerminal StartShell(Profile profile, uint cols, uint rows) => throw new NotSupportedException();
    public void LaunchRdp(string content) => throw new NotSupportedException();
    public void Copy(string text) { }
}
