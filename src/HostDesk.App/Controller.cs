using Renci.SshNet.Messages.Transport;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Text.Json;

using HostDesk.Core;
using HostDesk.Diagnostics;
using HostDesk.Tools;

using Renci.SshNet;
using Renci.SshNet.Common;
using HostDesk.Ssh;
using Session = HostDesk.Ssh.Session;

namespace HostDesk.App;

internal interface IDesktop
{
    string OpenFile();
    string[] OpenFiles() => [OpenFile()];
    string SaveFile(string name);
    string ReadClipboard();
    void Copy(string text);
    KeyVault? Vault => null;
    Task Generate(string path, string algorithm, string comment) => throw new NotSupportedException();
    Task NativeAction(string action, string? file) => throw new NotSupportedException();
    void LaunchRdp(string content);
    ITerminal StartShell(Profile profile, uint cols, uint rows);
}

internal sealed class Controller(Store store, string local, Action<object> send, IDesktop desktop, Policy policy)
{
    private sealed class Tab
    {
        public readonly CancellationTokenSource Lifetime = new();
        public readonly SemaphoreSlim Input = new(1);
        public ITerminal? Connection;
        public CancellationTokenSource? Transfer;
        public readonly Transfers Queue = new();
    }

    private readonly ConcurrentDictionary<string, Tab> tabs = new();
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<string>> requests = new();
    private readonly List<Task> jobs = [];
    private readonly Journal journal = new(local);
    private CancellationTokenSource? operation;
    public bool Active => !tabs.IsEmpty || operation != null;

    private Task Log(string name, string outcome, Guid? profile = null) => Task.Run(() =>
    {
        try { journal.Write(name,outcome,profile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            send(new { kind = "logError" });
        }
    });

    public async Task Stop()
    {
        operation?.Cancel();
        foreach (var tab in tabs.Values) tab.Lifetime.Cancel();
        foreach (var pending in requests.Values) pending.TrySetCanceled();
        await Task.WhenAny(Task.WhenAll(jobs), Task.Delay(5000));
    }

    private async Task<string> Ask(string id, string kind, object data, CancellationToken token)
    {
        var key = Guid.NewGuid();
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        requests[key] = reply;
        try
        {
            send(new { id, kind, key, data });
            return await reply.Task.WaitAsync(token);
        }
        finally { requests.TryRemove(key, out _); }
    }

    private static string Error(Exception e) => e switch
    {
        OperationCanceledException => "cancelled",
        SshAuthenticationException => "authFailed",
        SshPassPhraseNullOrEmptyException => "keyFailed",
        HostDesk.Ssh.UntrustedHostException => "untrusted",
        UnauthorizedAccessException { Message: "managed" } => "managedPolicy",
        SftpPermissionDeniedException or UnauthorizedAccessException => "denied",
        SftpPathNotFoundException => "missing",
        SshOperationTimeoutException or TimeoutException => "timeoutError",
        SocketException { SocketErrorCode: SocketError.ConnectionRefused } => "refused",
        SocketException => "unreachable",
        FileNotFoundException { FileName: "pwsh.exe" } => "noShell",
        FileNotFoundException { FileName: "mstsc.exe" } => "noRdp",
        JsonException or InvalidDataException => "invalid",
        IOException { Message: "tooLarge" } => "tooLarge",
        IOException { Message: "exists" } => "exists",
        InvalidOperationException { Message: "agent" } => "agentError",
        InvalidOperationException { Message: "duplicate" } => "duplicateName",
        SshConnectionException { DisconnectReason: DisconnectReason.KeyExchangeFailed } => "algorithms",
        SshException => "connectionError",
        _ => "failed"
    };

    public void Receive(JsonElement message)
    {
        var op = message.GetProperty("op").GetString()!;
        var id = message.TryGetProperty("id", out var value) ? value.GetString()! : "";
        if (op == "reply")
        {
            if (requests.TryGetValue(message.GetProperty("key").GetGuid(), out var request))
                request.TrySetResult(message.GetProperty("value").GetString()!);
            return;
        }
        jobs.RemoveAll(job => job.IsCompleted);
        jobs.Add(Handle(op, id, message));
    }

    private async Task Handle(string op, string id, JsonElement message)
    {
        var seq = message.GetProperty("seq").GetInt64();
        string Get(string name) => message.GetProperty(name).GetString()!;
        Profile ProfileValue() => message.GetProperty("profile").Deserialize<Profile>(Store.Json)!;
        bool audit = op is "connect" or "transfer" or "manage" or "save" or "remove" or "settings" or "import"
            or "renameKey" or "addAgent" or "changePhrase" or "elevate" or "export" or "importKey" or "generateKey" or "removeKey" or "rdp" or "forget" or "bundle";
        try
        {
            object? data = null;
            tabs.TryGetValue(id, out var current);
            policy.Check(op, op == "connect" ? ProfileValue() : null);
            switch (op)
            {
                case "clipboard":
                    var text = desktop.ReadClipboard();
                    if (text.Length > 200000) throw new InvalidDataException();
                    data = text;
                    break;
                case "copy": desktop.Copy(Get("text")); break;
                case "policy": data = policy; break;
                case "load": data = store.Current; break;
                case "stopOperation": operation?.Cancel(); break;
                case "check":
                case "bundle":
                    if (operation != null) throw new InvalidOperationException();
                    operation = new CancellationTokenSource();
                    try
                    {
                        var token = operation.Token;
                        if (op == "check")
                        {
                            var method = Get("method");
                            var path = method == "shaFile" ? desktop.OpenFile() : null;
                            var result = await Task.Run(() => Checks.Run(method,Get("host"),message.GetProperty("port").GetInt32(),
                                Get("text"),Get("expected"),path,token),token);
                            data = result;
                            await Log(method,result.Status);
                        }
                        else
                        {
                            var zip = desktop.SaveFile("HostDesk.zip");
                            var files = message.GetProperty("files").Deserialize<Dictionary<string,string>>(Store.Json)!;
                            await Task.Run(() => Bundle.Save(zip,files,token),token);
                        }
                    }
                    finally { operation.Dispose(); operation = null; }
                    break;
                case "events":
                    data = await Task.Run(journal.Recent);
                    break;
                case "attachment":
                    var attachment = desktop.OpenFile();
                    data = await Task.Run(() => ProfileExchange.Read(attachment));
                    break;
                case "system":
                    data = $"{Environment.OSVersion} · .NET {Environment.Version} · HostDesk 0.1.0 · {store.Current.Language}";
                    break;
                case "clean":
                    data = await Task.Run(() => Bundle.Clean(Get("text"), message.GetProperty("hide").GetBoolean()));
                    break;
                case "saveText":
                    var target = desktop.SaveFile("HostDesk.txt");
                    await File.WriteAllTextAsync(target,Get("text"));
                    break;
                case "keys":
                    data = await Task.Run(() => desktop.Vault?.List() ?? []);
                    break;
                case "renameKey":
                    await Task.Run(() => desktop.Vault!.Rename(message.GetProperty("keyId").GetGuid(),Get("name")));
                    break;
                case "elevate":
                case "addAgent":
                    await desktop.NativeAction(op,op == "elevate" ? null : desktop.OpenFile());
                    break;
                case "removeKey":
                    var keyId = message.GetProperty("keyId").GetGuid();
                    if (store.Current.Profiles.Any(p => p.KeyId == keyId)) throw new InvalidOperationException();
                    await Task.Run(() => desktop.Vault!.Remove(keyId));
                    break;
                case "publicKey":
                    var destination = desktop.SaveFile("id.pub");
                    await Task.Run(() =>
                    {
                        var publicKey = desktop.Vault!.List().Single(k => k.Id == message.GetProperty("keyId").GetGuid());
                        File.WriteAllText(destination, publicKey.Public + "\n");
                    });
                    break;
                case "changePhrase":
                case "importKey":
                case "generateKey":
                    var keyPath = op == "generateKey" ? desktop.SaveFile("id_hostdesk") : desktop.OpenFile();
                    Guid? replace = null;
                    if (op == "changePhrase")
                    {
                        replace = message.GetProperty("keyId").GetGuid();
                        var currentPhrase = await Ask(id,"passphrase",Path.GetFileName(keyPath),CancellationToken.None);
                        if (currentPhrase.Length == 0) throw new OperationCanceledException();
                        await Task.Run(() =>
                        {
                            if (new FileInfo(keyPath).Length > 1048576) throw new InvalidDataException();
                            using var original = new PrivateKeyFile(keyPath,currentPhrase[1..]);
                            var expected = desktop.Vault!.List().Single(k => k.Id == replace);
                            if (KeyVault.Describe(original,expected.Name).Fingerprint != expected.Fingerprint)
                                throw new InvalidDataException();
                        });
                        await desktop.NativeAction(op,keyPath);
                    }
                    if (op == "generateKey") await desktop.Generate(keyPath,Get("algorithm"),Get("name"));
                    var reply = await Ask(id,"passphrase",Path.GetFileName(keyPath), CancellationToken.None);
                    if (reply.Length == 0) throw new OperationCanceledException();
                    await Task.Run(() => desktop.Vault!.Import(keyPath, Get("name"),reply[1..],replace));
                    break;
                case "rdp":
                    var profile = ProfileValue();
                    var rdp = profile.Rdp ?? throw new InvalidDataException();
                    await Task.Run(() =>
                    {
                        desktop.LaunchRdp(rdp.Render(profile));
                        File.AppendAllText(Path.Combine(local, "security.log"), $"{DateTimeOffset.UtcNow:O} rdp {profile.Endpoint}\n");
                    });
                    data = await Task.Run(() => store.Update(w => w.Remember(profile.Id)));
                    break;
                case "preview":
                    var file = desktop.OpenFile();
                    data = await Task.Run(() =>
                    {
                        return Get("format") == "ssh"
                            ? OpenSshConfig.Parse(OpenSshFiles.Expand(file), Environment.UserName)
                            : new SshPreview(ProfileExchange.Parse(ProfileExchange.Read(file)).Profiles, []);
                    });
                    break;
                case "import":
                    var incoming = message.GetProperty("profiles").Deserialize<Profile[]>(Store.Json)!;
                    var decisions = message.GetProperty("decisions").Deserialize<string[]>()!;
                    data = await Task.Run(() => store.Update(w => ProfileExchange.Merge(w, incoming, decisions)));
                    break;
                case "export":
                    var output = desktop.SaveFile("HostDesk.json");
                    await Task.Run(() =>
                    {
                        var bytes = ProfileExchange.Export(store.Current);
                        var temp = output + "." + Guid.NewGuid();
                        try
                        {
                            File.WriteAllBytes(temp, bytes);
                            File.Move(temp, output, true);
                        }
                        finally { File.Delete(temp); }
                    });
                    break;
                case "save":
                    data = await Task.Run(() => store.Update(w => w.Upsert(ProfileValue())));
                    break;
                case "remove":
                    data = await Task.Run(() => store.Update(w => w.Remove(message.GetProperty("profileId").GetGuid())));
                    break;
                case "knownImport":
                    var knownPath = desktop.OpenFile();
                    data = await Task.Run(() =>
                    {
                        var hosts = ProfileExchange.Read(knownPath);
                        return store.Update(w => w with { Hosts = OpenSshFiles.KnownHosts(hosts,w.Hosts) });
                    });
                    break;
                case "forget":
                    data = await Task.Run(() => store.Update(w =>
                    {
                        var hosts = new Dictionary<string, HostKey>(w.Hosts);
                        hosts.Remove(Get("endpoint"));
                        return w with { Hosts = hosts };
                    }));
                    break;
                case "settings":
                    data = await Task.Run(() => store.Update(w => w with
                    {
                        Theme = Get("theme"), Language = Get("language"),
                        Bindings = message.GetProperty("bindings").Deserialize<Dictionary<string,string>>(Store.Json)!,
                        DarkTerminal = message.GetProperty("darkTerminal").GetBoolean(),
                        Sidebar = message.GetProperty("sidebar").GetInt32(), Files = message.GetProperty("files").GetInt32()
                    }));
                    break;
                case "connect":
                    var tab = new Tab();
                    if (!tabs.TryAdd(id, tab)) throw new InvalidOperationException();
                    await Run(id, tab, ProfileValue(), message);
                    break;
                case "close": current?.Lifetime.Cancel(); break;
                case "cancel": current?.Transfer?.Cancel(); break;
                case "input":
                case "resize":
                    if (current?.Connection is not { } connection) break;
                    await current.Input.WaitAsync(current.Lifetime.Token);
                    try
                    {
                        await Task.Run(() =>
                        {
                            if (op == "input") connection.Write(Get("text"));
                            else connection.Resize(message.GetProperty("cols").GetUInt32(), message.GetProperty("rows").GetUInt32());
                        });
                    }
                    finally { current.Input.Release(); }
                    break;
                case "pickTransfer":
                    if (current?.Connection?.Files is not { } remote) throw new IOException();
                    data = current.Queue.Pick(desktop,remote,message.TryGetProperty("name",out var name)
                        ? name.GetString() : null);
                    break;
                case "control":
                    current?.Queue.Control(message.GetProperty("job").GetGuid(),Get("action"));
                    break;
                case "transfer":
                    if (current?.Connection?.Files is not { } service) throw new IOException();
                    var job = message.GetProperty("job").GetGuid();
                    await current.Queue.Run(service,job,Get("name"),message.GetProperty("replace").GetBoolean(),
                        (done,total) => send(new { id, kind = "progress", data = new { job,done,total } }),current.Lifetime.Token);
                    break;
                case "list":
                case "manage":
                    if (current?.Connection?.Files is null) throw new IOException();
                    data = await Transfer(id, current, op, message);
                    break;
                default: throw new InvalidDataException();
            }
            if (audit) await Log(op == "connect" ? "disconnect" : op,"success");
            send(new { seq, data });
        }
        catch (Exception e)
        {
            if (audit) await Log(op,Error(e));
            send(new { seq, error = Error(e) });
        }
    }

    private async Task Run(string id, Tab tab, Profile profile, JsonElement message)
    {
        var token = tab.Lifetime.Token;
        try
        {
            profile.Validate();
            string? file = null;
            if (profile.PowerShell == null && profile.Auth == "key")
            {
                file = desktop.OpenFile();
            }
            await Task.Run(async () =>
            {
                tab.Connection = profile.PowerShell != null
                    ? desktop.StartShell(profile, message.GetProperty("cols").GetUInt32(), message.GetProperty("rows").GetUInt32())
                    : await Connect(id, profile, file, message, token);
                if (profile.Id != Guid.Empty) store.Update(w => w.Remember(profile.Id));
                await Log("connect","success",profile.Id);
                send(new { id, kind = "connected", data = new { tab.Connection.Algorithms, files = tab.Connection.Files != null } });
                await tab.Connection.Read(bytes => Ask(id, "output", bytes, token), token);
            }, token);
        }
        finally
        {
            tab.Lifetime.Cancel();
            try { await Task.Run(() => tab.Connection?.Dispose()); }
            finally { tabs.TryRemove(id, out _); }
        }
    }

    private async Task<Session> Connect(string id, Profile profile, string? file, JsonElement message, CancellationToken token)
    {
        async Task<string> Secret(string kind, string? prompt = null)
        {
            var result = await Ask(id, kind, prompt ?? profile.Endpoint, token);
            return result.Length == 0 ? throw new OperationCanceledException() : result[1..];
        }
        if (file != null && new FileInfo(file).Length > 1024 * 1024) throw new InvalidDataException();
        using var key = profile.Auth == "managed"
            ? desktop.Vault!.Unlock(profile.KeyId!.Value,await Secret("passphrase"))
            : file == null ? null : new PrivateKeyFile(file, await Secret("passphrase"));
        using var agent = profile.Auth == "agent" ? await AgentKeys.Open(token) : null;
        using AuthenticationMethod auth = profile.Auth switch
        {
            "agent" => new PrivateKeyAuthenticationMethod(profile.User, agent!),
            "key" or "managed" => new PrivateKeyAuthenticationMethod(profile.User, key!),
            "interactive" => new KeyboardInteractiveAuthenticationMethod(profile.User),
            _ => new PasswordAuthenticationMethod(profile.User, await Secret("password"))
        };
        if (auth is KeyboardInteractiveAuthenticationMethod interactive)
            interactive.AuthenticationPrompt += (_, args) =>
            {
                foreach (var item in args.Prompts)
                    item.Response = Secret("challenge", item.Request[..Math.Min(item.Request.Length, 512)]).GetAwaiter().GetResult();
            };

        bool Verify(HostKey presented) => store.Verify(profile.Endpoint, presented, old =>
        {
            Log(old == null ? "trust" : "changed","verify",profile.Id).GetAwaiter().GetResult();
            var result = Ask(id, "trust", new { profile.Endpoint, presented, old }, token).GetAwaiter().GetResult();
            return result switch
            {
                "once" => Trust.Once, "save" => Trust.Save, "replace" => Trust.Replace, _ => Trust.Cancel
            };
        }, () => File.AppendAllText(Path.Combine(local, "security.log"), $"{DateTimeOffset.UtcNow:O} host-key-changed {profile.Endpoint}\n"));

        return await Session.Open(profile, auth, Verify, message.GetProperty("cols").GetUInt32(),
            message.GetProperty("rows").GetUInt32(), token);
    }

    private async Task<object?> Transfer(string id, Tab tab, string op, JsonElement message)
    {
        if (tab.Transfer != null) throw new InvalidOperationException();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(tab.Lifetime.Token);
        tab.Transfer = cancel;
        var token = cancel.Token;
        var files = tab.Connection!.Files!;

        try
        {
            if (op == "list")
            {
                var entries = await Task.Run(() => files.List(message.GetProperty("path").GetString()!, token), token);
                return new { entries, path = files.Directory };
            }
            return await Task.Run(() => files.Manage(message.GetProperty("action").GetString()!,
                message.GetProperty("name").GetString()!,message.GetProperty("value").GetString()!,token),token);
        }
        finally { tab.Transfer = null; }
    }
}
