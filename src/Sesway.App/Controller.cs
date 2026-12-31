using Renci.SshNet.Messages.Transport;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Text.Json;

using Sesway.Core;
using Sesway.Diagnostics;
using Sesway.Tools;

using Renci.SshNet;
using Renci.SshNet.Common;
using Sesway.Ssh;
using Session = Sesway.Ssh.Session;

namespace Sesway.App;

internal sealed class RdpFailure(int reason,int extended,string description,bool timeout = false,bool certificate = false) : IOException("rdpFailed")
{
    // Windows saw a certificate other than the one Sesway confirmed, and Sesway refused it.
    public bool Certificate { get; } = certificate;
    public int Reason { get; } = reason;
    public int Extended { get; } = extended;
    public string Detail { get; } = description[..Math.Min(512,description.Length)];
    public bool Timeout { get; } = timeout;
}

// What the host system can do. The interface hides what is missing instead of failing on use.
internal sealed record PlatformInfo(string Os = "windows", bool Wsl = true, bool Hello = true, bool CapturePrivacy = true,
    bool Elevate = true, bool OfflineUpdate = true, bool EmbeddedRdp = true, bool FileDrop = true, bool RemoteKeys = false);

internal interface IDesktop
{
    PlatformInfo Platform => new();
    byte[] ProtectSession(byte[] value) => value.ToArray();
    byte[] UnprotectSession(byte[] value) => value.ToArray();
    WslCatalog WslList();
    Task<string> Resources() => throw new NotSupportedException();
    string OpenFile();
    string[] OpenFiles() => [OpenFile()];
    string SaveFile(string name);
    IReadOnlyList<(string Key, IReadOnlyDictionary<string,object> Values)> PuttySessions() => [];
    void OpenRelease(string url) => throw new NotSupportedException();
    Task<string?> LatestRelease(CancellationToken token) => Task.FromResult<string?>(null);
    string ReadClipboard();
    void Alert(string text) { }
    void Copy(string text);
    void CopySecret(string text) => throw new NotSupportedException();
    Task<bool> HelloConsent() => Task.FromResult(false);
    bool CapturePrivacy(bool? enabled) => false;
    KeyVault? Vault => null;
    Task Generate(string path, string algorithm, string comment) => throw new NotSupportedException();
    Task NativeAction(string action, string? file) => throw new NotSupportedException();
    void LaunchRdp(string content);
    Task<RdpCertificate?> InspectRdp(Profile profile,CancellationToken token) => RdpCertificate.Inspect(profile,token);
    Task<bool> RdpRequiresNla(Profile profile,CancellationToken token) => RdpCertificate.RequiresNla(profile,token);
    // Let the embedded Windows client accept exactly the certificate Sesway verified.
    void TrustRdp(string host,string sha256) { }
    void ForgetRdp(string host,string sha256) { }
    Task Embed(string id, Profile profile, RdpCredential credential, Action connected, CancellationToken token, Func<Task> loggedIn, Action<string> phase) => throw new NotSupportedException();
    void Position(string id, int x, int y, int width, int height, IReadOnlyList<(int X,int Y,int Width,int Height)> over) { }
    // System key combinations for an embedded RDP tab: ctrlAltDel, win, altTab, ctrlShiftEsc, printScreen.
    void RemoteKeys(string id, string keys) => throw new NotSupportedException();
    PasswordSafe Passwords { get; }
    bool IsLocked => Passwords.Locked;
    void Lock() => Passwords.Dispose();
    void Reveal(string path) => throw new NotSupportedException();
    // The folder downloads go to without asking.
    string Downloads => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
    // Opens a downloaded document in the system's app. The caller has checked SafeName.Openable.
    void Launch(string path) => throw new NotSupportedException();
    Task<bool> PrepareUpdate(string file, string local, Func<string,string,Task<bool>> confirm, CancellationToken token)
        => throw new NotSupportedException();
    ITerminal StartShell(Profile profile, uint cols, uint rows);
}

internal sealed class Controller(Store store, string local, Action<object> send, IDesktop desktop, Policy policy, Profile[]? shared = null)
{
    // The page sends whole documents from the editor, so a message may be much longer than a document.
    public const int MessageLimit = 48_000_000;

    private sealed class Tab(IDesktop owner)
    {
        public readonly CancellationTokenSource Lifetime = new();
        public readonly SemaphoreSlim Input = new(1);
        public ITerminal? Connection;
        public VncLink? Screen;
        // Set by the interface once noVNC has signed in, or with the reason it could not.
        public volatile string? ScreenState;
        public Profile? Profile;
        public CancellationTokenSource? Transfer;
        public readonly SemaphoreSlim FilesGate = new(1);
        public readonly ConcurrentDictionary<string,CancellationTokenSource> Tools = new();
        public Transfers Queue = new();
        public readonly Privileges Privileges = new(owner.ProtectSession,owner.UnprotectSession);
        public readonly SessionCapture Capture = new();
    }

    private readonly ConcurrentDictionary<string, Tab> tabs = new();
    private sealed record Pending(bool Output,TaskCompletionSource<string> Completion);
    private readonly ConcurrentDictionary<Guid, Pending> requests = new();
    private readonly List<Task> jobs = [];
    private readonly ConcurrentDictionary<string,CancellationTokenSource> probes = new();
    private readonly Journal journal = new(local);
    private readonly Dictionary<Guid,Profile> sharedProfiles = (shared ?? []).ToDictionary(p => p.Id);
    private CancellationTokenSource? operation;
    private string? latestBundle;
    private bool updating;
    private readonly ConcurrentDictionary<Guid,byte> rejected = new();
    public bool Unsaved { get; private set; }
    public bool Active => Unsaved || !tabs.IsEmpty || operation != null;

    private Task Log(string name, string outcome, Guid? profile = null) => Task.Run(() =>
    {
        try { journal.Write(name,outcome,profile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            send(new { kind = "logError" });
        }
    });

    public void StopForwards()
    {
        foreach (var tab in tabs.Values)
        {
            tab.Privileges.Revoke();
            if (tab.Connection is Session session) session.StopForwards();
        }
        send(new { kind="portsClosed" });
    }

    public async Task Stop()
    {
        operation?.Cancel();
        foreach (var probe in probes.Values) probe.Cancel();
        foreach (var tab in tabs.Values) tab.Lifetime.Cancel();
        foreach (var pending in requests.Values) pending.Completion.TrySetCanceled();
        await Task.WhenAny(Task.WhenAll(jobs), Task.Delay(5000));
        desktop.Passwords.Dispose();
    }

    private async Task<string> Ask(string id, string kind, object data, CancellationToken token)
    {
        var key = Guid.NewGuid();
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        requests[key] = new(kind is "output" or "vncData",reply);
        try
        {
            send(new { id, kind, key, data });
            return await reply.Task.WaitAsync(token);
        }
        finally
        {
            requests.TryRemove(key, out _);
            if (kind == "sudoPassword") send(new {id,kind="sudoEnd"});
        }
    }

    private static string Error(Exception e) => e switch
    {
        OperationCanceledException => "cancelled",
        ServerError error => error.Message,
        IOException { Message: "noWsl" or "noDistro" or "missingDistro" } => e.Message,
        IOException { Message: "remoteChanged" or "ownerMismatch" } => e.Message,
        System.Security.Cryptography.CryptographicException => "wrongMaster",
        RdpFailure { Certificate: true } => "rdpCertificateRefused",
        RdpFailure { Timeout: true } => "rdpTimeout",
        IOException { Message: "rdpFailed" } => "rdpFailed",
        IOException { Message: "keyFailed" or "keyPassphrase" or "keyPublic" or "keyUnsupported" or "keySignature" } => e.Message,
        FileNotFoundException { FileName: "sshKey" } => "keyMissing",
        SshAuthenticationException => "authFailed",
        SshPassPhraseNullOrEmptyException => "keyFailed",
        Sesway.Ssh.UntrustedHostException => "untrusted",
        UnauthorizedAccessException { Message: "managed" } => "managedPolicy",
        SftpPermissionDeniedException or UnauthorizedAccessException => "denied",
        SftpPathNotFoundException => "missing",
        SshOperationTimeoutException or TimeoutException => "timeoutError",
        SocketException { SocketErrorCode: SocketError.ConnectionRefused } => "refused",
        SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse or SocketError.AccessDenied } => "portBusy",
        SocketException => "unreachable",
        FileNotFoundException { FileName: "pwsh.exe" } => "noShell",
        FileNotFoundException { FileName: "mstsc.exe" } => "noRdp",
        FileNotFoundException { FileName: "freerdp" } => "noRdpClient",
        JsonException or InvalidDataException => "invalid",
        IOException { Message: "tooLarge" } => "tooLarge",
        IOException { Message: "notText" } => "notText",
        IOException { Message: "exists" } => "exists",
        IOException { Message: "updateSigned" } => "updateSigned",
        IOException { Message: "updateVersion" } => "updateVersion",
        IOException { Message: "updateFailed" } => "updateFailed",
        IOException { Message: "keyInstallFailed" } => "keyInstallFailed",
        InvalidOperationException { Message: "updateOpenSessions" } => "updateOpenSessions",
        InvalidOperationException { Message: "busy" } => "busy",
        InvalidOperationException { Message: "agent" } => "agentError",
        InvalidOperationException { Message: "duplicate" } => "duplicateName",
        InvalidOperationException { Message: "importEncrypted" } => "importEncrypted",
        SshConnectionException { DisconnectReason: DisconnectReason.KeyExchangeFailed } => "algorithms",
        SshException => "connectionError",
        _ => "failed"
    };

    private readonly ConcurrentDictionary<string,(Profile Profile,Transfers Queue)> resume = new();
    public void ReceiveDrop(string raw,string[] paths)
    {
        if (desktop.IsLocked || raw.Length > 1024) return;
        try
        {
            var input = JsonSerializer.Deserialize<JsonElement>(raw,Store.Json);
            if (!input.TryGetProperty("dropTab",out var name) || name.ValueKind != JsonValueKind.String) return;
            var id = name.GetString()!;
            if (!tabs.TryGetValue(id,out var tab) || tab.Connection?.Files is not {} files) return;
            var batch = tab.Queue.Pick(desktop,files,null,paths);
            send(new {kind="drop",id,data=batch});
        }
        catch (Exception) { send(new {kind="dropError"}); }
    }

    public void Receive(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("op",out var operation)
            || operation.ValueKind != JsonValueKind.String) return;
        var op = operation.GetString()!;
        var id = message.TryGetProperty("id",out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        if (op == "reply")
        {
            if (!message.TryGetProperty("key",out var key) || key.ValueKind != JsonValueKind.String ||
                !key.TryGetGuid(out var guid) || !requests.TryGetValue(guid,out var request)) return;
            if (request.Output) request.Completion.TrySetResult("");
            else if (desktop.IsLocked || desktop.Passwords.Locked) request.Completion.TrySetCanceled();
            else if (message.TryGetProperty("value",out var answer)
                && answer.ValueKind == JsonValueKind.String) request.Completion.TrySetResult(answer.GetString()!);
            return;
        }
        if (!message.TryGetProperty("seq",out var seq) || seq.ValueKind != JsonValueKind.Number || !seq.TryGetInt64(out _)) return;
        jobs.RemoveAll(job => job.IsCompleted);
        jobs.Add(Handle(op, id, message));
    }

    private async Task Handle(string op, string id, JsonElement message)
    {
        var seq = message.GetProperty("seq").GetInt64();
        string Get(string name) => message.GetProperty(name).GetString()!;
        Profile ProfileValue() => message.GetProperty("profile").Deserialize<Profile>(Store.Json)!;
        Guid? AuditProfile()
        {
            if (message.TryGetProperty("profile", out var profile) && profile.ValueKind == JsonValueKind.Object &&
                profile.TryGetProperty("id", out var uid) && uid.ValueKind == JsonValueKind.String && uid.TryGetGuid(out var id))
                return id;
            if (message.TryGetProperty("profileId", out var value) && value.ValueKind == JsonValueKind.String &&
                value.TryGetGuid(out var found)) return found;
            return null;
        }
        Profile LaunchProfile()
        {
            var profile = ProfileValue();
            return sharedProfiles.GetValueOrDefault(profile.Id,profile);
        }
        bool audit = op is "sudoRevoke" or "forgetSudo" or "hello" or "backupSettings" or "restoreSettings" or "copySecret" or "relay" or "writeDocument" or "folder" or "master" or "forgetSecret" or "saveSecret" or "lock" or "offlineUpdate" or "connect" or "transfer" or "manage" or "save" or "remove" or "settings" or "import"
            or "installKey" or "renameKey" or "addAgent" or "changePhrase" or "elevate" or "export" or "ansibleExport" or "importKey" or "generateKey" or "removeKey" or "rdp" or "vnc" or "forget" or "forgetRdp" or "bundle" or "broadcast";
        string auditName = op is "connect" or "vnc" ? "disconnect" : op;
        try
        {
            object? data = null;
            tabs.TryGetValue(id, out var current);
            if (updating && op is "connect" or "rdp" or "vnc" or "elevate" or "bundle" or "check")
                throw new InvalidOperationException("updateOpenSessions");
            if ((desktop.IsLocked || desktop.Passwords.Locked) && op is not ("close" or "cancel" or "rdpBounds" or "stopOperation"))
                throw new UnauthorizedAccessException();
            policy.Check(op, op == "connect" ? LaunchProfile() : null);
            switch (op)
            {
                case "dirty":
                    Unsaved = message.GetProperty("value").GetBoolean();
                    break;
                case "wslList":
                    data = await Task.Run(desktop.WslList);
                    break;
                case "localResources":
                    data = await Task.Run(desktop.Resources);
                    break;
                case "stopTool":
                    if (current != null && current.Tools.TryGetValue(Get("requestId"),out var running)) running.Cancel();
                    break;
                case "alert":
                    desktop.Alert(Get("text")[..Math.Min(200,Get("text").Length)]);
                    break;
                case "stopProbe":
                    if (probes.TryGetValue(id,out var pendingProbe)) pendingProbe.Cancel();
                    break;
                case "probe":
                    using (var probe = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                    {
                        if (probes.Count >= 8 || !probes.TryAdd(id,probe)) throw new ServerError("busy");
                        try
                        {
                            var type = Get("method");
                            if (type is not ("ping" or "tcp" or "tls" or "web")) throw new InvalidDataException();
                            data = await Task.Run(() => Checks.Run(type,Get("host"),message.GetProperty("port").GetInt32(),
                                "","",null,probe.Token));
                        }
                        finally { probes.TryRemove(id,out _); }
                    }
                    break;
                case "capturePrivacy":
                    data = desktop.CapturePrivacy(message.TryGetProperty("enabled",out var enabled) ? enabled.GetBoolean() : null);
                    break;
                case "podForward":
                    if (current?.Connection is not Session podTransport || current.Profile?.Legacy != false)
                        throw new InvalidDataException();
                    audit = true;
                    var pod = message.GetProperty("request").Deserialize<ServerRequest>(Store.Json)!;
                    var podId = Get("requestId");
                    using (var pendingPod = CancellationTokenSource.CreateLinkedTokenSource(current.Lifetime.Token))
                    {
                        if (!current.Tools.TryAdd(podId,pendingPod)) throw new ServerError("busy");
                        try
                        {
                            data = await Task.Run(() => podTransport.ForwardPod(pod,pendingPod.Token),pendingPod.Token);
                            if (desktop.IsLocked) await Task.Run(podTransport.StopForwards);
                        }
                        finally { current.Tools.TryRemove(podId,out _); }
                    }
                    break;
                case "tunnel":
                    if (current?.Connection is not Session transport || current.Profile?.Legacy != false)
                        throw new InvalidDataException();
                    var route = message.TryGetProperty("route",out var entry) ? entry.Deserialize<Route>(Store.Json) : null;
                    var actionName = Get("action");
                    audit = actionName != "list";
                    data = await Task.Run(() => transport.ChangeRoute(actionName,route),current.Lifetime.Token);
                    if (desktop.IsLocked) await Task.Run(transport.StopForwards);
                    break;
                case "databasePorts":
                    if (current?.Connection is not Session portSession || current.Profile?.Legacy != false)
                        throw new InvalidDataException();
                    var verb = Get("action");
                    audit = verb != "list";
                    data = portSession.DatabasePorts(verb,message.GetProperty("port").GetUInt32())
                        .Select(item => new { local=item.Local, remote=item.Remote });
                    break;
                case "catalog":
                    var catalogPath = message.GetProperty("download").GetBoolean() ? null : desktop.OpenFile();
                    if (operation != null) throw new ServerError("busy");
                    using (var fetching = new CancellationTokenSource())
                    {
                        operation = fetching;
                        try { data = await Task.Run(() => ControlCatalog.Read(catalogPath,fetching.Token)); }
                        finally { operation = null; }
                    }
                    break;
                case "linuxScript":
                    data = Get("kind") == "check" ? LinuxTools.Check : LinuxTools.Harden;
                    break;
                case "sudoRevoke":
                    current?.Privileges.Revoke();
                    break;
                case "server":
                    if (current?.Connection is not { } toolSession || current.Profile?.PowerShell != null) throw new IOException();
                    var request = message.GetProperty("request").Deserialize<ServerRequest>(Store.Json)!;
                    var ownerProfile = current.Profile!;
                    var managed = toolSession is Session && Privileges.Requires(request.Action,current.Privileges.Active);
                    if (ownerProfile.Sudo == "off" || ownerProfile.Legacy)
                    {
                        if (request.Action is "sudoProbe" or "sudoRead" or "sudoWrite" or "sudoList" or "sudoMode"
                            or "linuxRootCheck" or "linuxMembership" or "linuxPolicy") throw new ServerError("sudoDisabled");
                        managed = false;
                    }
                    var plan = managed ? null : request.Action == "linuxPolicy" ? LinuxTools.Policy(ownerProfile,request) : ServerPlan.Build(request);
                    audit = managed || plan!.Changes;
                    auditName = request.Action == "linuxPolicy" ? "linux-" + request.Kind : request.Action;
                    var requestId = Get("requestId");
                    using (var lifetime = CancellationTokenSource.CreateLinkedTokenSource(current.Lifetime.Token))
                    {
                        if (current.Tools.Count >= 4 || !current.Tools.TryAdd(requestId,lifetime)) throw new ServerError("busy");
                        try
                        {
                            var stop = lifetime.Token;
                            if (managed && toolSession is Session privilegedSsh)
                            {
                                var pin = privilegedSsh.HostPin;
                                bool Pinned() => ownerProfile.Id != Guid.Empty && !policy.DisablePasswordSaving &&
                                    !sharedProfiles.ContainsKey(ownerProfile.Id) &&
                                    store.Current.Profiles.Contains(ownerProfile) &&
                                    store.Current.Hosts.GetValueOrDefault(ownerProfile.Endpoint)?.Sha256 == pin;
                                async Task<SudoAnswer> Authorize(CancellationToken ct)
                                {
                                    ct.ThrowIfCancellationRequested();
                                    var safe = desktop.Passwords;
                                    var saved = Pinned() && safe.SavedSudo().Contains(ownerProfile.Id);
                                    var reuse = Pinned() && ownerProfile.Sudo == "ssh" && ownerProfile.Auth == "password"
                                        && safe.Saved().Contains(ownerProfile.Id);
                                    var json = await Ask(id,"sudoPassword",new
                                    {
                                        action=request.Action, name=request.Name,
                                        verb=request.Action == "linuxService" ? request.Value : "",
                                        canSave=Pinned(),saved,reuse,mode=ownerProfile.Sudo
                                    },ct);
                                    ct.ThrowIfCancellationRequested();
                                    if (json == "") throw new OperationCanceledException();
                                    using var reply = JsonDocument.Parse(json);
                                    var form = reply.RootElement;
                                    var source = form.GetProperty("source").GetString();
                                    var password = source switch
                                    {
                                        "saved" when saved && Pinned() => safe.ReadSudo(ownerProfile,pin),
                                        "ssh" when reuse && Pinned() && Saved(ownerProfile,pin) is {} login =>
                                            System.Text.Encoding.UTF8.GetBytes(login),
                                        "manual" => System.Text.Encoding.UTF8.GetBytes(form.GetProperty("password").GetString()!),
                                        _ => null
                                    };
                                    return new SudoAnswer(password ?? throw new ServerError("sudoUnavailable"),
                                        form.GetProperty("remember").GetBoolean(),
                                        source=="manual" && Pinned() && form.GetProperty("save").GetBoolean());
                                }
                                void Save(byte[] bytes)
                                {
                                    try
                                    {
                                        if (!Pinned()) throw new UnauthorizedAccessException();
                                        desktop.Passwords.SaveSudo(ownerProfile,pin,bytes);
                                    }
                                    catch { send(new {kind="secretFailed"}); }
                                }
                                auditName = "sudo-"+auditName;
                                data = await Task.Run(() =>
                                {
                                    if (desktop.IsLocked) throw new OperationCanceledException();
                                    return current.Privileges.Execute(privilegedSsh,ownerProfile,request,Authorize,Save,stop);
                                },stop);
                            }
                            else data = await Task.Run(() => toolSession.Execute(plan!,stop),stop);
                        }
                        finally { current.Tools.TryRemove(requestId,out _); }
                    }
                    break;
                case "security":
                    data = new { configured = desktop.Passwords.Configured, saved = desktop.Passwords.Saved(), sudo = desktop.Passwords.SavedSudo() };
                    break;
                case "hello":
                    var enableHello = message.GetProperty("enable").GetBoolean();
                    if (enableHello && (!desktop.Passwords.Configured || !await desktop.HelloConsent()))
                        throw new ServerError("helloFailed");
                    await Task.Run(() => store.Update(w => w with {Preferences=new(w.Preferences){["hello"]=enableHello ? "true" : "false"}}));
                    break;
                case "copySecret":
                    var sourceProfile = store.Current.Profiles.Single(p => p.Id == message.GetProperty("profileId").GetGuid());
                    var identity = store.Current.Hosts.GetValueOrDefault(sourceProfile.Endpoint)?.Sha256;
                    var secretText = desktop.Passwords.Read(sourceProfile,identity) ?? throw new UnauthorizedAccessException();
                    desktop.CopySecret(secretText);
                    break;
                case "backupSettings":
                case "restoreSettings":
                    var restoring = op == "restoreSettings";
                    if (restoring && !tabs.IsEmpty) throw new ServerError("updateOpenSessions");
                    var backupFile = restoring ? desktop.OpenFile() : desktop.SaveFile("Sesway.hdb");
                    if (desktop.IsLocked) throw new UnauthorizedAccessException();
                    var passphrase = Get("password");
                    await Task.Run(() =>
                    {
                        if (restoring)
                        {
                            if (new FileInfo(backupFile).Length > SettingsBackup.Limit) throw new InvalidDataException();
                            var restored = SettingsBackup.Import(File.ReadAllBytes(backupFile),passphrase);
                            restored.Preferences.Remove("hello");
                            if (!tabs.IsEmpty) throw new ServerError("updateOpenSessions");
                            store.Update(_ => restored with {PasteProtection=policy.ForcePasteConfirmation || restored.PasteProtection});
                        }
                        else
                        {
                            var payload = SettingsBackup.Export(store.Current,passphrase);
                            var partial = backupFile + "." + Guid.NewGuid();
                            try
                            {
                                File.WriteAllBytes(partial,payload);
                                File.Move(partial,backupFile,true);
                            }
                            finally { File.Delete(partial); }
                        }
                    });
                    break;
                case "master":
                    await Task.Run(() => desktop.Passwords.Configure(Get("current"),Get("password")));
                    break;
                case "lock":
                    if (!desktop.Passwords.Configured) throw new InvalidOperationException();
                    desktop.Lock();
                    break;
                case "saveSecret":
                    var targetId = message.GetProperty("profileId").GetGuid();
                    var owner = store.Current.Profiles.Single(p => p.Id == targetId);
                    if (owner.Rdp != null || policy.DisablePasswordSaving || sharedProfiles.ContainsKey(targetId))
                        throw new InvalidOperationException();
                    await Task.Run(() => desktop.Passwords.Save(owner,Get("secret"),store.Current.Hosts.GetValueOrDefault(owner.Endpoint)?.Sha256));
                    rejected.TryRemove(targetId,out _);
                    break;
                case "forgetSudo":
                case "forgetSecret":
                    var forgotten = message.GetProperty("profileId").GetGuid();
                    foreach (var open in tabs.Values.Where(t => t.Profile?.Id == forgotten)) open.Privileges.Revoke();
                    await Task.Run(() => desktop.Passwords.Remove(forgotten,op=="forgetSudo",op=="forgetSecret"));
                    break;
                case "pickKey":
                    var choice = desktop.OpenFile();
                    if (choice.StartsWith(@"\\") || new FileInfo(choice).Length > 1048576) throw new InvalidDataException();
                    data = choice;
                    break;
                case "folder":
                    data = await Task.Run(() => store.Update(w => w.Folder(Get("before"),Get("after"))));
                    break;
                case "clipboard":
                    var text = desktop.ReadClipboard();
                    if (text.Length > 200000) throw new InvalidDataException();
                    data = text;
                    break;
                case "copy": desktop.Copy(Get("text")); break;
                case "releaseCheck":
                    using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                        data = await desktop.LatestRelease(limit.Token) is { } latest ? Release.Parse(latest) : null;
                    break;
                case "openRelease":
                    var page = Get("url");
                    if (!Release.IsPage(page)) throw new InvalidDataException();
                    desktop.OpenRelease(page);
                    break;
                case "policy": data = policy; break;
                case "platform": data = desktop.Platform; break;
                case "sharedProfiles": data = sharedProfiles.Values.ToArray(); break;
                case "load": data = store.Current; break;
                case "offlineUpdate":
                    if (Active || updating) throw new InvalidOperationException("updateOpenSessions");
                    updating = true;
                    var installed = false;
                    try
                    {
                        operation = new CancellationTokenSource();
                        var selected = desktop.OpenFile();
                        var updateToken = operation.Token;
                        installed = await Task.Run(() => desktop.PrepareUpdate(selected,local,
                            async (version,publisher) => await Ask(id,"updateReview",new { version,publisher },updateToken) == "yes",
                            updateToken),updateToken);
                        if (!installed) throw new OperationCanceledException();
                        data = true;
                    }
                    finally
                    {
                        operation?.Dispose();
                        operation = null;
                        updating = installed;
                    }
                    break;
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
                            var path = method == "shaFile" || method == "compareFiles" ? desktop.OpenFile() : null;
                            var second = method == "compareFiles" ? desktop.OpenFile() : null;
                            var options = new CheckOptions(
                                message.TryGetProperty("sni",out var sni) ? sni.GetString() : null,
                                message.TryGetProperty("ignoreSpaces",out var spaces) && spaces.GetBoolean(), second,
                                message.TryGetProperty("dnsType",out var queryType) ? queryType.GetString() : null,
                                message.TryGetProperty("resolver",out var resolver) ? resolver.GetString() : null);
                            var result = await Task.Run(() => Checks.Run(method,Get("host"),message.GetProperty("port").GetInt32(),
                                Get("text"),Get("expected"),path,token,options),token);
                            data = result;
                            await Log(method,result.Status);
                        }
                        else
                        {
                            latestBundle = null;
                            var zip = desktop.SaveFile("Sesway.zip");
                            var files = message.GetProperty("files").Deserialize<Dictionary<string,string>>(Store.Json)!;
                            await Task.Run(() => Bundle.Save(zip,files,token),token);
                            latestBundle = zip;
                        }
                    }
                    finally { operation.Dispose(); operation = null; }
                    break;
                case "revealLicense":
                    desktop.Reveal(Path.Combine(AppContext.BaseDirectory,"licenses","LICENSE.txt"));
                    break;
                case "revealBundle":
                    if (latestBundle != null) desktop.Reveal(latestBundle);
                    break;
                case "events":
                    data = await Task.Run(journal.Recent);
                    break;
                case "attachment":
                    var attachment = desktop.OpenFile();
                    data = await Task.Run(() => ProfileExchange.Read(attachment));
                    break;
                case "system":
                    data = $"{Environment.OSVersion} · .NET {Environment.Version} · Sesway {typeof(Controller).Assembly.GetName().Version?.ToString(3)} · {store.Current.Language}";
                    break;
                case "clean":
                    data = await Task.Run(() => Bundle.Clean(Get("text"), message.GetProperty("hide").GetBoolean()));
                    break;
                case "saveText":
                    var extension = message.TryGetProperty("format",out var format) ? format.GetString() : "txt";
                    if (extension is not ("txt" or "csv" or "json" or "pem")) throw new InvalidDataException();
                    var target = desktop.SaveFile("Sesway." + extension);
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
                case "installKey":
                    if (current?.Connection is not Session ssh || current.Profile is not { } endpoint)
                        throw new InvalidOperationException();
                    var selectedKey = message.GetProperty("keyId").GetGuid();
                    var info = await Task.Run(() => desktop.Vault!.List().Single(k => k.Id == selectedKey));
                    var line = AuthorizedKey.InstallCommand(info.Public);
                    var server = endpoint.User + "@" + endpoint.Endpoint;
                    var installToken = current.Lifetime.Token;
                    if (await Ask(id,"keyCommand",new { server,command = line,fingerprint = info.Fingerprint },installToken) != "yes")
                        throw new OperationCanceledException();
                    await Task.Run(() => ssh.InstallPublicKey(info.Public,installToken),installToken);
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
                    var keyPath = op == "generateKey" ? desktop.SaveFile("id_sesway") : desktop.OpenFile();
                    Guid? replace = null;
                    if (op == "changePhrase")
                    {
                        replace = message.GetProperty("keyId").GetGuid();
                        var currentPhrase = await Ask(id,"passphrase",Path.GetFileName(keyPath),CancellationToken.None);
                        if (currentPhrase.Length == 0) throw new OperationCanceledException();
                        await Task.Run(() =>
                        {
                            if (new FileInfo(keyPath).Length > 1048576) throw new InvalidDataException();
                            KeyFile.Check(File.ReadAllBytes(keyPath));
                            using var original = KeyFile.Open(phrase => new PrivateKeyFile(keyPath,phrase),currentPhrase[1..])
                                ?? throw new IOException("keyPassphrase");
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
                case "rdpBounds":
                    int Coord(string key) => Math.Clamp(message.GetProperty(key).GetInt32(),0,32768);
                    // Page menus and dialogs that lie over the remote screen.
                    var over = new List<(int X,int Y,int Width,int Height)>();
                    if (message.TryGetProperty("holes",out var holes) && holes.ValueKind == JsonValueKind.Array)
                        foreach (var hole in holes.EnumerateArray().Take(8))
                            if (hole.ValueKind == JsonValueKind.Object && hole.TryGetProperty("x",out var hx) && hx.TryGetInt32(out var left)
                                && hole.TryGetProperty("y",out var hy) && hy.TryGetInt32(out var top)
                                && hole.TryGetProperty("width",out var hw) && hw.TryGetInt32(out var holeWidth)
                                && hole.TryGetProperty("height",out var hh) && hh.TryGetInt32(out var holeHeight) && holeWidth > 0 && holeHeight > 0)
                                over.Add((Math.Clamp(left,0,32768),Math.Clamp(top,0,32768),Math.Min(holeWidth,32768),Math.Min(holeHeight,32768)));
                    desktop.Position(id,Coord("x"),Coord("y"),Coord("width"),Coord("height"),over);
                    break;
                case "remoteKeys":
                    if (!tabs.TryGetValue(id,out var keyTab) || keyTab.Profile?.Rdp == null) throw new InvalidOperationException();
                    var combination = Get("keys");
                    if (combination is not ("ctrlAltDel" or "win" or "altTab" or "ctrlShiftEsc" or "printScreen")) throw new InvalidDataException();
                    desktop.RemoteKeys(id,combination);
                    break;
                case "rdp":
                    var profile = LaunchProfile();
                    var rdp = profile.Rdp ?? throw new InvalidDataException();
                    profile.Validate();
                    // Without the embedded Windows client every RDP profile opens in the system's own client.
                    if (!desktop.Platform.EmbeddedRdp && !rdp.External)
                    {
                        rdp = rdp with { External = true };
                        profile = profile with { Rdp = rdp };
                    }
                    // "Full" opens the embedded desktop at the tab size. Window mode keeps the profile size.
                    if (!rdp.External && rdp.Screen != "window" && message.TryGetProperty("width",out var tabWidth) && tabWidth.TryGetInt32(out var pixelWidth)
                        && message.TryGetProperty("height",out var tabHeight) && tabHeight.TryGetInt32(out var pixelHeight)
                        && pixelWidth >= 200 && pixelHeight >= 200)
                    {
                        rdp = rdp with { Width = Math.Min(pixelWidth,8192) & ~1, Height = Math.Min(pixelHeight,8192) };
                        profile = profile with { Rdp = rdp };
                    }
                    try { rdp.Identity(profile.User); }
                    catch (InvalidDataException) { throw new ServerError("rdpAccount"); }
                    if (!rdp.External)
                    {
                        var remoteTab = new Tab(desktop) { Profile = profile };
                        bool strict = false;
                        RdpCheck? check = null;
                        RdpCredential? credential = null;
                        // Only a credential that reached Windows and did not sign in counts as rejected.
                        bool attempted = false, online = false;
                        if (!tabs.TryAdd(id,remoteTab)) throw new InvalidOperationException();
                        try
                        {
                            var token = remoteTab.Lifetime.Token;
                            var once = message.TryGetProperty("once",out var flag) && flag.ValueKind == JsonValueKind.True;
                            check = await CheckRdp(id,profile,token);
                            token.ThrowIfCancellationRequested();
                            if (desktop.IsLocked || desktop.Passwords.Locked) throw new OperationCanceledException();
                            once |= !check.AllowVault;
                            var savedRdp = once ? null : Saved(profile);
                            // A server that accepts only NLA (GNOME Remote Desktop) never shows its own sign-in
                            // screen, so typing the password there is not offered and a profile set to it asks here.
                            // Never probed past a gateway.
                            bool nla = false;
                            if (savedRdp == null && rdp.Gateway.Length == 0)
                            {
                                nla = await desktop.RdpRequiresNla(profile,token);
                                token.ThrowIfCancellationRequested();
                            }
                            bool switched = nla && rdp.ServerSignIn;
                            if (switched && !sharedProfiles.ContainsKey(profile.Id) && store.Current.Profiles.Any(p => p.Id == profile.Id))
                            {
                                await Task.Run(() => store.Update(w => w.Profiles.FirstOrDefault(p => p.Id == profile.Id) is { Rdp: { ServerSignIn: true } own } stored
                                    ? w.Upsert(stored with { Rdp = own with { ServerSignIn = false } }) : w));
                                send(new {kind="profilesChanged",id});
                            }
                            if (savedRdp != null) credential = RdpCredential.Stored(savedRdp,check.Handed);
                            else if (rdp.ServerSignIn && !nla) credential = RdpCredential.OnServer(check.Verified,check.Handed);
                            else
                            {
                                var canSave = !once && !policy.DisablePasswordSaving && !sharedProfiles.ContainsKey(profile.Id)
                                    && store.Current.Profiles.Any(p => p.Id == profile.Id);
                                var answer = await Ask(id,"password",new { canSave,check.Pinned,check.Unavailable,nla,switched },token);
                                if (answer.Length == 0) throw new OperationCanceledException();
                                if (answer == "@" && nla) throw new InvalidDataException();
                                if (answer == "@")
                                {
                                    // "Don't ask again": the password is typed on the server's sign-in screen from now on.
                                    if (!sharedProfiles.ContainsKey(profile.Id) && store.Current.Profiles.Any(p => p.Id == profile.Id))
                                    {
                                        await Task.Run(() => store.Update(w => w.Profiles.FirstOrDefault(p => p.Id == profile.Id) is { Rdp: { } own } stored
                                            ? w.Upsert(stored with { Rdp = own with { ServerSignIn = true } }) : w));
                                        send(new {kind="profilesChanged",id});
                                    }
                                    credential = RdpCredential.OnServer(check.Verified,check.Handed);
                                }
                                else credential = RdpCredential.Entered(answer[1..],answer[0] == '+',!canSave,check.Verified,check.Handed);
                            }
                            if (rdp.Gateway == "" && store.Current.RdpCertificates.GetValueOrDefault(profile.Endpoint) != check.Pin)
                                throw new ServerError("rdpPinChanged");
                            strict = credential.AuthenticationLevel == Rdp.RequireAuthentication;
                            attempted = true;
                            // Servers that never report a sign-in (xrdp, GNOME Remote Desktop) count as
                            // connected once their session is up; only a reported sign-in saves a password.
                            Task? recorded = null;
                            Task Record() => recorded ??= RecordRdp(profile);
                            await desktop.Embed(id,profile,credential,() =>
                            {
                                online = true;
                                send(new { kind = "connected", id, data = new { algorithms = "RDP", files = false } });
                                _ = Record();
                            },token, async () =>
                            {
                                if (credential.Remember && !token.IsCancellationRequested) RememberSecret(profile,credential.Password);
                                await Record();
                            },phase => send(new { kind="rdpStage",id,data=phase }));
                            if (!online) throw new IOException("rdpFailed");
                        }
                        catch (RdpFailure failure)
                        {
                            if (!online) rejected[profile.Id] = 0;
                            send(new {kind="rdpFailure",id,data=new {failure.Reason,failure.Extended,failure.Detail,failure.Timeout,failure.Certificate,strict,serverSignIn=credential is { CredSsp: false }}});
                            throw;
                        }
                        catch
                        {
                            if (attempted && !online) rejected[profile.Id] = 0;
                            throw;
                        }
                        finally
                        {
                            tabs.TryRemove(id,out _);
                            remoteTab.Lifetime.Dispose();
                            if (check?.Temporary is { } oneTime)
                            {
                                try { desktop.ForgetRdp(profile.Host,oneTime); }
                                catch (Exception trustError) when (trustError is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
                            }
                        }
                        break;
                    }
                    await Task.Run(() =>
                    {
                        desktop.LaunchRdp(rdp.Render(profile));
                        File.AppendAllText(Path.Combine(local, "security.log"), $"{DateTimeOffset.UtcNow:O} rdp {profile.Endpoint}\n");
                    });
                    data = await Task.Run(() => store.Update(w => w.Remember(profile.Id)));
                    break;
                case "preview":
                    var importFormat = Get("format");
                    if (importFormat == "putty")
                    {
                        data = await Task.Run(() => ForeignImport.Putty(desktop.PuttySessions(), Environment.UserName));
                        break;
                    }
                    if (importFormat == "rdp")
                    {
                        var rdpFiles = desktop.OpenFiles();
                        if (rdpFiles.Length > 1000) throw new InvalidDataException();
                        data = await Task.Run(() => ForeignImport.RdpFiles(rdpFiles.Select(f =>
                            (Path.GetFileNameWithoutExtension(f), ForeignImport.ReadText(f))).ToArray(), Environment.UserName));
                        break;
                    }
                    var file = desktop.OpenFile();
                    data = await Task.Run(() => importFormat switch
                    {
                        "ssh" => OpenSshConfig.Parse(OpenSshFiles.Expand(file), Environment.UserName),
                        "mremoteng" => ForeignImport.MRemoteNg(ForeignImport.ReadText(file), Environment.UserName),
                        "rdcman" => ForeignImport.Rdcman(ForeignImport.ReadText(file), Environment.UserName),
                        "mobaxterm" => ForeignImport.MobaXterm(ForeignImport.ReadAnsiText(file), Environment.UserName),
                        "json" => new SshPreview(ProfileExchange.Parse(ProfileExchange.Read(file)).Profiles, []),
                        "ansible" => Ansible.Parse(ForeignImport.ReadText(file), Environment.UserName),
                        _ => throw new InvalidDataException()
                    });
                    break;
                case "import":
                    var incoming = message.GetProperty("profiles").Deserialize<Profile[]>(Store.Json)!;
                    var decisions = message.GetProperty("decisions").Deserialize<string[]>()!;
                    var jumps = message.TryGetProperty("jumps",out var jumpList) && jumpList.ValueKind == JsonValueKind.Array
                        ? jumpList.Deserialize<string?[]>() : null;
                    var keepKeys = message.TryGetProperty("keys",out var keepList) && keepList.ValueKind == JsonValueKind.True;
                    data = await Task.Run(() => store.Update(w => ProfileExchange.Merge(w, incoming, decisions, jumps, keepKeys)));
                    break;
                case "export":
                    var output = desktop.SaveFile("Sesway.json");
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
                case "ansibleInventory":
                case "ansibleExport":
                    // Profiles come from the store, never from the page, so the inventory matches what is saved.
                    var chosen = message.GetProperty("profileIds").Deserialize<Guid[]>()!;
                    var known = store.Current.Profiles.Concat(sharedProfiles.Values).ToArray();
                    if (op == "ansibleInventory")
                    {
                        data = Ansible.Inventory(known, chosen, message.GetProperty("keyFiles").GetBoolean());
                        break;
                    }
                    var inventoryText = Ansible.Inventory(known, chosen, true);
                    var inventoryPath = desktop.SaveFile("inventory.yml");
                    await Task.Run(() =>
                    {
                        var temp = inventoryPath + "." + Guid.NewGuid();
                        try
                        {
                            File.WriteAllText(temp, inventoryText, new System.Text.UTF8Encoding(false));
                            File.Move(temp, inventoryPath, true);
                        }
                        finally { File.Delete(temp); }
                    });
                    break;
                case "ansiblePlaybook":
                    data = desktop.OpenFile();
                    break;
                case "save":
                    var edited = ProfileValue();
                    if (sharedProfiles.ContainsKey(edited.Id)) throw new UnauthorizedAccessException("managed");
                    data = await Task.Run(() => store.Update(w => w.Upsert(edited)));
                    break;
                case "remove":
                    var remove = message.GetProperty("profileId").GetGuid();
                    if (sharedProfiles.ContainsKey(remove)) throw new UnauthorizedAccessException("managed");
                    data = await Task.Run(() =>
                    {
                        desktop.Passwords.Remove(remove);
                        return store.Update(w => w.Remove(remove));
                    });
                    break;
                case "knownImport":
                    var knownPath = desktop.OpenFile();
                    data = await Task.Run(() =>
                    {
                        var hosts = ProfileExchange.Read(knownPath);
                        return store.Update(w => w with { Hosts = OpenSshFiles.KnownHosts(hosts,w.Hosts) });
                    });
                    break;
                case "forgetRdp":
                    data = await Task.Run(() => store.Update(w =>
                    {
                        var pins = new Dictionary<string,string>(w.RdpCertificates);
                        if (!pins.Remove(Get("endpoint"),out var pin) || pin != Get("sha256"))
                            throw new ServerError("rdpPinChanged");
                        return w with { RdpCertificates = pins };
                    }));
                    // Withdraw the acceptance Sesway handed to the Windows client, if it is still this certificate.
                    var unpinned = Get("endpoint");
                    var unpinnedSplit = unpinned.LastIndexOf(':');
                    if (unpinnedSplit > 0)
                    {
                        try { desktop.ForgetRdp(unpinned[..unpinnedSplit],Get("sha256")); }
                        catch (Exception trustError) when (trustError is IOException or UnauthorizedAccessException or System.Security.SecurityException
                            or InvalidDataException or FormatException) { }
                    }
                    break;
                case "forget":
                    data = await Task.Run(() => store.Update(w =>
                    {
                        var hosts = new Dictionary<string, HostKey>(w.Hosts);
                        hosts.Remove(Get("endpoint"));
                        return w with { Hosts = hosts };
                    }));
                    break;
                case "preference":
                    var preference = Get("name");
                    if (preference is not ("commands" or "history" or "tunnels" or "sets" or "display" or "endpoints" or "updates" or "ansible"))
                        throw new InvalidDataException();
                    var content = Get("value");
                    await Task.Run(() => store.Update(w => w with { Preferences = new(w.Preferences){[preference]=content} }));
                    break;
                case "layout":
                    var layout = message.GetProperty("layout").Deserialize<Layout>(Store.Json)!;
                    await Task.Run(() => store.Update(w => w with { Layout = layout }));
                    break;
                case "settings":
                    data = await Task.Run(() => store.Update(w => w with
                    {
                        LockMinutes = message.TryGetProperty("lockMinutes",out var minutes) ? minutes.GetInt32() : w.LockMinutes,
                        Theme = Get("theme"), Language = Get("language"),
                        Bindings = message.GetProperty("bindings").Deserialize<Dictionary<string,string>>(Store.Json)!,
                        DarkTerminal = message.GetProperty("darkTerminal").GetBoolean(),
                        PasteProtection = policy.ForcePasteConfirmation ||
                            !message.TryGetProperty("pasteProtection",out var protect) || protect.GetBoolean(),
                        Sidebar = message.GetProperty("sidebar").GetInt32(), Files = message.GetProperty("files").GetInt32()
                    }));
                    break;
                case "vnc":
                    await OpenVnc(id,LaunchProfile(),message);
                    break;
                case "vncState":
                    // The interface reports the RFB outcome; only the known codes are accepted.
                    var screenState = Get("state");
                    if (current?.Screen == null || current.ScreenState != null && current.ScreenState != "ready"
                        || screenState is not ("ready" or "vncAuthFailed" or "vncProtocol")) break;
                    current.ScreenState = screenState;
                    if (screenState == "ready")
                    {
                        if (current.Profile!.Id != Guid.Empty) await Task.Run(() => store.Update(w => w.Remember(current.Profile.Id)));
                        await Log("vnc","success",current.Profile.Id);
                    }
                    else current.Lifetime.Cancel();
                    break;
                case "vncSend":
                    // Synchronous on purpose: messages reach the server in the order the interface sent them.
                    if (current?.Screen is not { } screen || !screen.Send(Convert.FromBase64String(Get("data"))))
                        throw new IOException();
                    break;
                case "connect":
                    if (LaunchProfile().RemoteScreen) throw new InvalidDataException();
                    var tab = new Tab(desktop);
                    if (!tabs.TryAdd(id, tab)) throw new InvalidOperationException();
                    var launched = LaunchProfile();
                    if (resume.TryGetValue(id,out var saved) && saved.Profile == launched) tab.Queue = saved.Queue;
                    resume[id] = (launched,tab.Queue);
                    await Run(id, tab, launched, message);
                    break;
                case "close": current?.Lifetime.Cancel(); resume.TryRemove(id,out _); break;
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
                case "recordStart":
                    if (current?.Connection == null) throw new IOException();
                    var raw = message.GetProperty("raw").GetBoolean();
                    var capturePath = desktop.SaveFile(raw ? "Sesway-session.log" : "Sesway-session.txt");
                    await Task.Run(() => current.Capture.Start(capturePath,raw,current.Lifetime.Token));
                    break;
                // The page asks for this when a session joins typing into several sessions: only the journal entry.
                case "broadcast": break;
                case "recordStop":
                    if (current != null) await current.Capture.Stop();
                    break;
                case "pickTransfer":
                    if (current?.Connection?.Files is not { } remote) throw new IOException();
                    data = current.Queue.Pick(desktop,remote,message.TryGetProperty("name",out var name)
                        ? name.GetString() : null);
                    break;
                case "download":
                    // Straight to the Downloads folder, or to a private folder to open once it arrives.
                    if (current?.Connection?.Files is not { } origin) throw new IOException();
                    data = current.Queue.Fetch(origin,[.. message.GetProperty("names").EnumerateArray().Select(n => n.GetString()!)],
                        message.GetProperty("open").GetBoolean() ? null : desktop.Downloads,Path.Combine(local,"Opened"));
                    break;
                case "savedFile":
                    if (current == null) throw new IOException();
                    var arrived = current.Queue.Saved(message.GetProperty("job").GetGuid());
                    if (Get("action") == "reveal") desktop.Reveal(arrived);
                    else if (SafeName.Openable(Path.GetFileName(arrived)) && File.Exists(arrived)) desktop.Launch(arrived);
                    else throw new InvalidDataException();
                    break;
                case "control":
                    current?.Queue.Control(message.GetProperty("job").GetGuid(),Get("action"));
                    break;
                case "transfer":
                    if (current?.Connection?.Files is not { } service) throw new IOException();
                    var job = message.GetProperty("job").GetGuid();
                    data = await current.Queue.Run(service,job,Get("name"),message.GetProperty("replace").GetBoolean(),
                        (done,total) => send(new { id, kind = "progress", data = new { job,done,total } }),current.Lifetime.Token);
                    break;
                case "readDocument":
                case "relay":
                case "writeDocument":
                case "list":
                case "manage":
                    if (current?.Connection?.Files is null) throw new IOException();
                    data = await Transfer(id, current, op, message);
                    break;
                default: throw new InvalidDataException();
            }
            if (audit) await Log(auditName,"success",AuditProfile());
            send(new { seq, data });
        }
        catch (Exception e)
        {
            if (audit) await Log(op is "connect" or "vnc" ? op : auditName,Error(e),AuditProfile());
            send(new { seq, error = Error(e) });
        }
    }

    private async Task Run(string id, Tab tab, Profile profile, JsonElement message)
    {
        var token = tab.Lifetime.Token;
        List<IDisposable> gateways = [];
        try
        {
            profile.Validate();
            if (profile.Wsl != null)
            {
                var catalog = await Task.Run(desktop.WslList,token);
                profile = profile with { Wsl = catalog.Resolve(profile.Wsl) };
                token.ThrowIfCancellationRequested();
            }
            tab.Profile = profile;
            tab.Privileges.Changed += seconds => send(new {id,kind="sudoStatus",data=seconds});
            string? file = null;
            if (!profile.LocalShell && profile.Auth == "key")
            {
                file = profile.KeyPath == "" ? desktop.OpenFile() : profile.KeyPath;
                if (!File.Exists(file)) throw new FileNotFoundException(null,"sshKey");
                if (profile.KeyPath == "" && profile.Id != Guid.Empty && !sharedProfiles.ContainsKey(profile.Id) && !policy.DisableProfiles)
                {
                    var save = await Ask(id,"rememberPath",file,token);
                    if (save == "yes")
                    {
                        var original = profile;
                        profile = profile with { KeyPath = file };
                        await Task.Run(() => store.Update(w => w.Profiles.Contains(original) ? w.Upsert(profile) : w));
                        send(new { id, kind = "keyPath", data = file });
                    }
                }
            }
            await Task.Run(async () =>
            {
                tab.Connection = profile.LocalShell
                    ? desktop.StartShell(profile, message.GetProperty("cols").GetUInt32(), message.GetProperty("rows").GetUInt32())
                    : await Connect(id, profile, file, message, token, gateways);
                if (profile.Id != Guid.Empty) store.Update(w => w.Remember(profile.Id));
                await Log("connect","success",profile.Id);
                send(new { id, kind = "connected", data = new { tab.Connection.Algorithms, files = tab.Connection.Files != null,distribution = profile.Wsl?.Distribution } });
                if (!profile.LocalShell && profile.StartupCommand.Length > 0
                    && await Ask(id,"startupReview",profile.StartupCommand,token) == "yes")
                {
                    await tab.Input.WaitAsync(token);
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        tab.Connection.Write(profile.StartupCommand + "\r");
                    }
                    finally { tab.Input.Release(); }
                }
                await tab.Connection.Read(async bytes =>
                {
                    try { await tab.Capture.Write(bytes,token); }
                    catch (IOException)
                    {
                        try { await tab.Capture.Stop(); }
                        catch (IOException) { }
                        send(new { id, kind = "recordFailed" });
                    }
                    await Ask(id,"output",bytes,token);
                },token);
            }, token);
        }
        finally
        {
            tab.Lifetime.Cancel();
            tab.Privileges.Dispose();
            try
            {
                await Task.Run(() =>
                {
                    tab.Connection?.Dispose();
                    lock (gateways)
                        for (var i = gateways.Count - 1; i >= 0; i--) gateways[i].Dispose();
                });
                await tab.Capture.Stop();
            }
            finally { tabs.TryRemove(id, out _); }
        }
    }

    // VNC: Sesway opens the TCP connection, directly or through an SSH profile, and the interface
    // speaks RFB over it. Passwords are typed in the interface for each connection and never reach the vault.
    private async Task OpenVnc(string id,Profile profile,JsonElement message)
    {
        if (profile.Vnc == null) throw new InvalidDataException();
        profile.Validate();
        var tab = new Tab(desktop) { Profile = profile };
        if (!tabs.TryAdd(id,tab)) throw new InvalidOperationException();
        var token = tab.Lifetime.Token;
        List<IDisposable> gateways = [];
        try
        {
            var (host,port) = (profile.Host,profile.Port);
            if (profile.Via is Guid via)
            {
                policy.Check("tunnel");
                var gateway = tabs.Values.Where(t => t.Profile?.Id == via && t.Profile.Legacy == false &&
                        t.Connection is Session && !t.Lifetime.IsCancellationRequested).Select(t => (Session)t.Connection!).FirstOrDefault()
                    ?? await OpenGateway(id,via,message,token,gateways,0);
                var relay = gateway.Relay(host,port);
                lock (gateways) gateways.Add(new Closing(relay.Close));
                (host,port) = ("127.0.0.1",relay.Port);
            }
            tab.Screen = await VncLink.Connect(host,port,profile.Timeout,token);
            send(new { id, kind = "connected", data = new { algorithms = profile.Via == null ? "VNC" : "VNC · SSH", files = false } });
            try { await tab.Screen.Run(bytes => Ask(id,"vncData",bytes,token),token); }
            catch (OperationCanceledException) when (tab.ScreenState is { } failure && failure != "ready")
            {
                throw new ServerError(failure);
            }
            if (tab.ScreenState is null) throw new ServerError("vncProtocol");
        }
        finally
        {
            tab.Lifetime.Cancel();
            await Task.Run(() =>
            {
                tab.Screen?.Dispose();
                lock (gateways)
                    for (var i = gateways.Count - 1; i >= 0; i--) gateways[i].Dispose();
            });
            tabs.TryRemove(id,out _);
            tab.Lifetime.Dispose();
        }
    }

    private sealed class Closing(Action close) : IDisposable
    {
        private int done;
        public void Dispose() { if (Interlocked.Exchange(ref done,1) == 0) close(); }
    }

    // Verified: the certificate chain is trusted, so Windows checks strictly as well.
    // Handed: the user confirmed a private certificate in Sesway and it was recorded for the
    // Windows client; the connection then refuses any Windows certificate warning itself.
    // Temporary: a one-time acceptance to remove again after the session.
    private sealed record RdpCheck(bool AllowVault,string? Pin = null,bool Unavailable = false,bool Verified = false,
        string? Temporary = null,bool Handed = false)
    {
        public bool Pinned => Pin != null;
    }

    private async Task RecordRdp(Profile profile)
    {
        try
        {
            await Task.Run(() => store.Update(w => w.Remember(profile.Id)));
            await Log("rdp","success",profile.Id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }

    private async Task<RdpCheck> CheckRdp(string id,Profile profile,CancellationToken token)
    {
        // Never bypass a gateway by probing the private destination directly.
        if (profile.Rdp!.Gateway.Length != 0) return new(true);
        send(new {kind="rdpStage",id,data="rdpChecking"});
        var certificate = await desktop.InspectRdp(profile,token);
        token.ThrowIfCancellationRequested();
        var endpoint = profile.Endpoint;
        var pin = store.Current.RdpCertificates.GetValueOrDefault(endpoint);
        if (certificate == null)
        {
            if (pin != null) throw new ServerError("rdpPinMissing");
            return new(false,Unavailable:true);
        }
        if (pin != null)
        {
            if (pin != certificate.Sha256)
            {
                await Log("rdpCertificate","changed",profile.Id);
                await Ask(id,"rdpCertificate",new { endpoint,certificate,pin },token);
                throw new ServerError("rdpPinChanged");
            }
            if (!certificate.Current) throw new ServerError("rdpPinExpired");
            if (certificate.Trusted) return new(true,pin,Verified:true);
            return Handed(certificate) ? new(true,pin,Handed:true) : new(false,pin);
        }
        if (certificate.Trusted) return new(true,Verified:true);
        var answer = await Ask(id,"rdpCertificate",new { endpoint,certificate },token);
        if (answer == "once")
            return Handed(certificate) ? new(false,Temporary:certificate.Sha256,Handed:true) : new(false);
        if (answer != "save" || !certificate.Current) throw new OperationCanceledException();
        await Task.Run(() => store.Update(w =>
        {
            if (w.RdpCertificates.ContainsKey(endpoint)) throw new ServerError("rdpPinChanged");
            return w with { RdpCertificates = new(w.RdpCertificates) { [endpoint] = certificate.Sha256 } };
        }), token);
        await Log("rdpCertificate","trusted",profile.Id);
        send(new {kind="rdpTrusted",id});
        return Handed(certificate) ? new(true,certificate.Sha256,Handed:true) : new(false,certificate.Sha256);

        // The Windows client checks this record against the certificate on its own connection.
        bool Handed(RdpCertificate c)
        {
            if (c.Sha256.Length != 64 || !c.Current) return false;
            try
            {
                desktop.TrustRdp(profile.Host,c.Sha256);
                return true;
            }
            catch (Exception trustError) when (trustError is IOException or UnauthorizedAccessException or System.Security.SecurityException
                or InvalidDataException or FormatException or NotSupportedException)
            {
                return false;
            }
        }
    }

    private string? Saved(Profile profile,string? hostKey = null)
        => policy.DisablePasswordSaving || rejected.ContainsKey(profile.Id) || sharedProfiles.ContainsKey(profile.Id)
            ? null : desktop.Passwords.Read(profile,hostKey);

    private void RememberSecret(Profile profile,string secret,string? hostKey = null)
    {
        if (policy.DisablePasswordSaving || secret.Length == 0 || !store.Current.Profiles.Any(p => p.Id == profile.Id)
            || sharedProfiles.ContainsKey(profile.Id)) return;
        try
        {
            desktop.Passwords.Save(profile,secret,hostKey);
            rejected.TryRemove(profile.Id,out _);
        }
        catch { send(new { kind = "secretFailed" }); }
    }

    // A bastion that is not open in a tab is connected on demand without a shell and closed with the tab.
    private async Task<Session> OpenGateway(string id, Guid via, JsonElement message, CancellationToken token,
        List<IDisposable> owned, int depth)
    {
        var hop = store.Current.Profiles.FirstOrDefault(p => p.Id == via) ?? sharedProfiles.GetValueOrDefault(via);
        if (hop == null) throw new ServerError("gatewayMissing");
        if (depth >= 4 || hop.LocalShell || hop.RemoteScreen || hop.Legacy) throw new ServerError("openGateway");
        policy.Check("connect",hop);
        string? key = null;
        if (hop.Auth == "key")
        {
            if (hop.KeyPath == "" || !File.Exists(hop.KeyPath)) throw new ServerError("gatewayKey");
            key = hop.KeyPath;
        }
        var session = await Connect(id, hop, key, message, token, owned, depth + 1);
        lock (owned) owned.Add(session);
        await Log("gateway","success",hop.Id);
        return session;
    }

    private async Task<Session> Connect(string id, Profile profile, string? file, JsonElement message, CancellationToken token,
        List<IDisposable> owned, int depth = 0)
    {
        string? pendingSecret = null, verifiedKey = null, savedKey = null;
        bool approveBinding = false;
        async Task<string> Secret(string kind, object? prompt = null)
        {
            if (kind == "passphrase" && Saved(profile) is { } phrase) return phrase;
            if (kind == "password")
            {
                var pin = store.Current.Hosts.GetValueOrDefault(profile.Endpoint)?.Sha256;
                if (pin != null && Saved(profile,pin) is { } saved)
                {
                    savedKey = pin;
                    return saved;
                }
                // A password saved before first use or before 0.4 must be bound explicitly.
                if (Saved(profile) is { } unbound)
                {
                    approveBinding = true;
                    return pendingSecret = unbound;
                }
            }
            var result = await Ask(id, kind, prompt ?? profile.Endpoint, token);
            if (kind != "challenge" && result.StartsWith('+')) pendingSecret = result[1..];
            return result.Length == 0 ? throw new OperationCanceledException() : result[1..];
        }
        if (file != null && new FileInfo(file).Length > 1024 * 1024) throw new InvalidDataException();
        async Task<PrivateKeyFile?> OpenKey()
        {
            if (profile.Auth != "managed" && file == null) return null;
            PrivateKeyFile Read(string phrase) => file == null
                ? desktop.Vault!.Unlock(profile.KeyId!.Value,phrase) : new PrivateKeyFile(file,phrase);
            if (file != null) KeyFile.Check(await File.ReadAllBytesAsync(file,token));
            if (!KeyFile.Encrypted(Read)) return Read("");
            for (var attempt = 0; ; attempt++)
            {
                var phrase = await Secret("passphrase",attempt == 0 ? null : new { retry = true });
                if (KeyFile.Open(Read,phrase) is { } opened) return opened;
                // A saved or typed passphrase that does not open the key is never offered again.
                rejected[profile.Id] = 0;
                pendingSecret = null;
                if (attempt == 2) throw new IOException("keyPassphrase");
            }
        }
        using var key = await OpenKey();
        using var agent = profile.Auth == "agent" ? await AgentKeys.Open(token) : null;
        using AuthenticationMethod auth = profile.Auth switch
        {
            "agent" => new PrivateKeyAuthenticationMethod(profile.User, agent!),
            "key" or "managed" => new PrivateKeyAuthenticationMethod(profile.User, new OfferedKey(key!,profile.Legacy)),
            "interactive" => new KeyboardInteractiveAuthenticationMethod(profile.User),
            _ => new PasswordAuthenticationMethod(profile.User, await Secret("password"))
        };
        if (auth is KeyboardInteractiveAuthenticationMethod interactive)
            interactive.AuthenticationPrompt += (_, args) =>
            {
                foreach (var item in args.Prompts)
                    item.Response = Secret("challenge", item.Request[..Math.Min(item.Request.Length, 512)]).GetAwaiter().GetResult();
            };

        bool TrustServer(HostKey presented) => store.Verify(profile.Endpoint, presented, old =>
        {
            Log(old == null ? "trust" : "changed","verify",profile.Id).GetAwaiter().GetResult();
            var result = Ask(id, "trust", new { profile.Endpoint, presented, old }, token).GetAwaiter().GetResult();
            return result switch
            {
                "once" => Trust.Once, "save" => Trust.Save, "replace" => Trust.Replace, _ => Trust.Cancel
            };
        }, () => File.AppendAllText(Path.Combine(local, "security.log"), $"{DateTimeOffset.UtcNow:O} host-key-changed {profile.Endpoint}\n"));

        try
        {
            bool Verify(HostKey presented)
            {
                if (!TrustServer(presented)) return false;
                if (savedKey != null && presented.Sha256 != savedKey) return false;
                if (approveBinding && Ask(id,"authorizeSecret",new { profile.Endpoint,presented.Sha256 },token)
                    .GetAwaiter().GetResult() != "yes") return false;
                verifiedKey = presented.Sha256;
                return true;
            }
            Session? gateway = null;
            if (profile.Via is Guid via)
            {
                policy.Check("tunnel");
                gateway = tabs.Values.Where(t => t.Profile?.Id == via && t.Profile.Legacy == false &&
                    t.Connection is Session && !t.Lifetime.IsCancellationRequested).Select(t => (Session)t.Connection!).FirstOrDefault()
                    ?? await OpenGateway(id, via, message, token, owned, depth);
            }
            var session = await Session.Open(profile, auth, Verify, message.GetProperty("cols").GetUInt32(),
                message.GetProperty("rows").GetUInt32(), token,gateway,depth > 0);
            if (pendingSecret != null) RememberSecret(profile,pendingSecret,verifiedKey);
            return session;
        }
        catch (SshAuthenticationException) { rejected[profile.Id] = 0; throw; }
        // The key opened, but the system refused to sign with it (a crypto policy that forbids SHA-1).
        catch (System.Security.Cryptography.CryptographicException e) when (key != null) { throw new IOException("keySignature",e); }
    }

    private async Task<object?> Transfer(string id, Tab tab, string op, JsonElement message)
    {
        // One operation at a time per session. The panel reloads its list after every save, so the next
        // save or file waits for that instead of failing; only a long copy between servers outlasts the wait.
        if (!await tab.FilesGate.WaitAsync(TimeSpan.FromSeconds(15),tab.Lifetime.Token)) throw new InvalidOperationException("busy");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(tab.Lifetime.Token);
        tab.Transfer = cancel;
        var token = cancel.Token;
        var files = tab.Connection!.Files!;

        try
        {
            if (op is "readDocument" or "writeDocument")
            {
                string Field(string name) => message.GetProperty(name).GetString()!;
                if (Field("folder") != files.Directory) throw new IOException("remoteChanged");
                if (op == "readDocument")
                    return await Task.Run(() => files.ReadDocument(Field("name"),message.GetProperty("tail").GetBoolean(),token),token);
                return await Task.Run(() => files.SaveDocument(Field("name"),Field("revision"),Field("text"),
                    message.GetProperty("bom").GetBoolean(),token,
                    message.TryGetProperty("backup",out var backup) && backup.GetBoolean()),token);
            }
            if (op == "relay")
            {
                string Field(string name) => message.GetProperty(name).GetString()!;
                if (!tabs.TryGetValue(Field("destination"),out var other) || other == tab ||
                    other.Connection?.Files is not {} output) throw new IOException();
                if (files.Directory != Field("folder") || output.Directory != Field("targetFolder"))
                    throw new IOException("remoteChanged");
                // No waiting here: two copies in opposite directions would wait for each other.
                if (!other.FilesGate.Wait(0)) throw new InvalidOperationException("busy");
                other.Transfer = cancel;
                try
                {
                    using var link = other.Lifetime.Token.Register(cancel.Cancel);
                    await Task.Run(() => files.RelayTo(output,Field("name"),Field("newName"),
                        (done,total) => send(new { kind="relayProgress",id,done,total }),token),token);
                    return null;
                }
                finally { other.Transfer = null; other.FilesGate.Release(); }
            }
            if (op == "list")
            {
                var entries = await Task.Run(() => files.List(message.GetProperty("path").GetString()!, token), token);
                return new { entries, path = files.Directory };
            }
            await Task.Run(() => files.Manage(message.GetProperty("action").GetString()!,
                message.GetProperty("name").GetString()!,message.GetProperty("value").GetString()!,token),token);
            return null;
        }
        finally { tab.Transfer = null; tab.FilesGate.Release(); }
    }
}
