using System.Diagnostics;
using System.Text;
using AppKit;
using Foundation;
using Sesway.App;
using Sesway.Core;
using Sesway.Ssh;
using UserNotifications;

namespace Sesway.Mac;

// IDesktop for macOS. Features with no macOS counterpart yet keep the interface defaults
// (NotSupportedException or "off"): Windows Hello, capture exclusion, WSL and the MSI offline
// update. RDP opens in the tab through IronRDP (RemoteView).
internal sealed class MacDesktop(Host host, PasswordSafe passwords, LockScreen lockScreen, KeyProtector keys, string local) : IDesktop
{
    // Bundle identifier of Microsoft's Windows App (formerly Microsoft Remote Desktop).
    private const string WindowsApp = "com.microsoft.rdc.macos";

    public PlatformInfo Platform { get; } = new("macos",Wsl: false,Hello: false,CapturePrivacy: false,
        Elevate: false,OfflineUpdate: false,EmbeddedRdp: true,FileDrop: false,RemoteKeys: true);
    public byte[] ProtectSession(byte[] value) => keys.Protect(value);
    public byte[] UnprotectSession(byte[] value) => keys.Unprotect(value);
    public WslCatalog WslList() => new(false,[],"");
    public Task<string> Resources() => LocalResources.Read();
    public PasswordSafe Passwords => passwords;
    public bool IsLocked => lockScreen.IsLocked;
    public void Lock() => OnMain(lockScreen.Lock);
    public KeyVault Vault { get; } = new(Path.Combine(local,"Keys"),keys.Protect,keys.Unprotect);

    // AppKit objects live on the main thread. The controller usually calls from there, but
    // some calls come from worker threads.
    private static T OnMain<T>(Func<T> action)
    {
        if (NSThread.IsMain) return action();
        T result = default!;
        Exception? failure = null;
        NSApplication.SharedApplication.InvokeOnMainThread(() =>
        {
            try { result = action(); }
            catch (Exception error) { failure = error; }
        });
        if (failure != null) throw failure;
        return result;
    }

    private static void OnMain(Action action) => OnMain(() => { action(); return true; });

    private static string Chosen(NSSavePanel panel) =>
        panel.RunModal() == (nint)(long)NSModalResponse.OK && panel.Url?.Path is { } path ? path : throw new OperationCanceledException();

    public string OpenFile() => OnMain(() =>
    {
        var panel = NSOpenPanel.OpenPanel;
        panel.CanChooseFiles = true;
        panel.CanChooseDirectories = false;
        panel.AllowsMultipleSelection = false;
        panel.ShowsHiddenFiles = true;
        return Chosen(panel);
    });

    public string[] OpenFiles() => OnMain(() =>
    {
        var panel = NSOpenPanel.OpenPanel;
        panel.CanChooseFiles = true;
        panel.CanChooseDirectories = false;
        panel.AllowsMultipleSelection = true;
        if (panel.RunModal() != (nint)(long)NSModalResponse.OK) throw new OperationCanceledException();
        var files = panel.Urls.Select(u => u.Path).OfType<string>().ToArray();
        return files.Length > 0 ? files : throw new OperationCanceledException();
    });

    public string SaveFile(string name) => OnMain(() =>
    {
        var panel = NSSavePanel.SavePanel;
        panel.NameFieldStringValue = name;
        panel.CanCreateDirectories = true;
        return Chosen(panel);
    });

    // PuTTY for macOS (MacPorts, Homebrew) keeps one file per session in ~/.putty/sessions.
    public IReadOnlyList<(string Key, IReadOnlyDictionary<string,object> Values)> PuttySessions()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".putty","sessions");
        if (!Directory.Exists(folder)) return [];
        List<(string,IReadOnlyDictionary<string,object>)> sessions = [];
        string[] fields = ["HostName","PortNumber","UserName","Protocol","PublicKeyFile","PingIntervalSecs","ProxyMethod"];
        foreach (var file in Directory.EnumerateFiles(folder).Take(1000))
        {
            if (new FileInfo(file).Length > 256 * 1024) continue;
            Dictionary<string,object> values = [];
            foreach (var line in File.ReadLines(file))
            {
                var split = line.IndexOf('=');
                if (split > 0 && fields.Contains(line[..split])) values[line[..split]] = line[(split + 1)..];
            }
            sessions.Add((Path.GetFileName(file),values));
        }
        return sessions;
    }

    private static readonly System.Net.Http.HttpClient github = new() { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1024 * 1024 };

    // Anonymous request with a fixed user agent. Nothing about this computer or its profiles is sent.
    public async Task<string?> LatestRelease(CancellationToken token)
    {
        using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get,Release.Latest);
        request.Headers.UserAgent.ParseAdd("Sesway");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await github.SendAsync(request,token);
        return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(token) : null;
    }

    public void OpenRelease(string url)
    {
        if (!Release.IsPage(url)) throw new InvalidDataException();
        OnMain(() => NSWorkspace.SharedWorkspace.OpenUrl(new NSUrl(url)));
    }

    private static NSPasteboard Board => NSPasteboard.GeneralPasteboard;
    private static readonly string Text = NSPasteboardType.String.GetConstant()!;
    public string ReadClipboard() => OnMain(() => Board.GetStringForType(Text) ?? "");
    public void Copy(string text) => OnMain(() =>
    {
        Board.ClearContents();
        Board.SetStringForType(text,Text);
    });

    // The secret is removed again after 20 seconds or when Sesway locks or quits. It is marked
    // concealed and transient, so clipboard managers and Universal Clipboard leave it alone.
    private nint secret = -1;
    public void CopySecret(string text) => OnMain(() =>
    {
        Board.ClearContents();
        Board.SetStringForType(text,Text);
        Board.SetStringForType("","org.nspasteboard.ConcealedType");
        Board.SetStringForType("","org.nspasteboard.TransientType");
        Board.SetStringForType("","com.apple.is-remote-clipboard.disabled");
        var copied = secret = Board.ChangeCount;
        lockScreen.Locking -= ClearSecret;
        lockScreen.Locking += ClearSecret;
        NSTimer.CreateScheduledTimer(20,_ =>
        {
            if (secret == copied) ClearSecret();
        });
    });

    public void ClearSecret()
    {
        // Only clear what Sesway itself put there; never wipe something the user copied later.
        if (secret >= 0 && Board.ChangeCount == secret) Board.ClearContents();
        secret = -1;
    }

    private bool asked;
    public void Alert(string text) => OnMain(() =>
    {
        NSApplication.SharedApplication.RequestUserAttention(NSRequestUserAttentionType.InformationalRequest);
        var center = UNUserNotificationCenter.Current;
        void Post()
        {
            var content = new UNMutableNotificationContent { Title = "Sesway", Body = text };
            center.AddNotificationRequest(UNNotificationRequest.FromIdentifier(Guid.NewGuid().ToString(),content,null),_ => { });
        }
        if (asked) Post();
        else center.RequestAuthorization(UNAuthorizationOptions.Alert,(granted,_) =>
        {
            asked = true;
            if (granted) NSApplication.SharedApplication.BeginInvokeOnMainThread(Post);
        });
    });

    public bool CapturePrivacy(bool? enabled) =>
        enabled == true ? throw new NotSupportedException() : false;

    public ITerminal StartShell(Profile profile, uint cols, uint rows) =>
        profile.Wsl != null ? throw new IOException("noWsl") : Pty.Shell(profile,cols,rows);

    public Task Generate(string path, string algorithm, string comment)
    {
        if (File.Exists(path) || File.Exists(path + ".pub")) throw new IOException("exists");
        if (algorithm is not ("ed25519" or "3072" or "4096") || comment.Any(char.IsControl)) throw new InvalidDataException();
        List<string> args = ["-o","-a","64","-f",path,"-C",comment,"-t",algorithm == "ed25519" ? "ed25519" : "rsa"];
        if (algorithm != "ed25519") args.AddRange(["-b",algorithm]);
        return Interactive("ssh-keygen",args);
    }

    public Task NativeAction(string action, string? file)
    {
        if (action == "elevate") throw new NotSupportedException();
        if (file == null || !File.Exists(file)) throw new InvalidDataException();
        return action switch
        {
            "addAgent" => Interactive("ssh-add",[file]),
            "changePhrase" => Interactive("ssh-keygen",["-p","-f",file]),
            _ => throw new InvalidDataException()
        };
    }

    // OpenSSH tools read passphrases from their terminal. On Windows they run in a console
    // window; here they run on a private pseudo-terminal and every passphrase prompt is shown
    // as a Sesway password dialog. Typed text goes only to the tool, never to a file or log.
    private async Task Interactive(string tool, IEnumerable<string> args)
    {
        var path = Pty.Find([tool]) ?? throw new FileNotFoundException(null,tool);
        using var terminal = new Pty(path,[path, .. args],Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),200,24);
        var output = new StringBuilder();
        var asked = 0;
        var canceled = false;
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var reading = terminal.Read(async chunk =>
        {
            output.Append(Encoding.UTF8.GetString(chunk));
            var text = output.ToString();
            var line = text[(text.LastIndexOf('\n') + 1)..].Trim();
            if (!line.EndsWith(':') || !line.Contains("passphrase",StringComparison.OrdinalIgnoreCase)) return;
            output.Clear();
            if (++asked > 6) throw new IOException("keyFailed");
            var answer = await host.Secret(line);
            if (answer == null)
            {
                canceled = true;
                terminal.Dispose();
                return;
            }
            terminal.Write(answer + "\n");
        },stop.Token);
        var status = await terminal.Exited.WaitAsync(stop.Token);
        try { await reading; }
        catch (IOException) { }
        if (canceled) throw new OperationCanceledException();
        if (status != 0) throw new IOException("keyFailed");
    }

    // RDP opens in Microsoft's Windows App, which reads .rdp files, or in FreeRDP from Homebrew.
    // The file holds no password: Windows App asks for it itself.
    // Certificates the user confirmed in Sesway for a host, by SHA-256 (see Controller.CheckRdp).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> trustedRdp = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,RemoteView> rdpViews = new();
    internal RemoteView? View(string id) => rdpViews.GetValueOrDefault(id);

    public void TrustRdp(string host,string sha256) => trustedRdp[host] = sha256.ToUpperInvariant();
    public void ForgetRdp(string host,string sha256) => trustedRdp.TryRemove(KeyValuePair.Create(host,sha256.ToUpperInvariant()));

    // RDP in the tab through IronRDP. The server certificate must be one the system trusts for this
    // host name, or the exact certificate the user confirmed in Sesway (guarded credential).
    public async Task Embed(string id, Profile profile, RdpCredential credential, Action connected, CancellationToken token,
        Func<Task> loggedIn, Action<string> phase)
    {
        var rdp = profile.Rdp ?? throw new InvalidDataException();
        var (domain,user) = rdp.Identity(profile.User);
        Sesway.Remote.RemoteDesktop.MainThread ??= action => OnMain(action);
        phase("rdpOpening");
        Sesway.Remote.RemoteDesktop remote;
        try
        {
            remote = await Sesway.Remote.RemoteDesktop.Connect(new(profile.Host,profile.Port,user,domain,credential.Password,
                rdp.Width,rdp.Height,credential.CredSsp,rdp.Clipboard),(certificate,systemTrusted) =>
            {
                if (systemTrusted) return true;
                return credential.Guarded && trustedRdp.TryGetValue(profile.Host,out var confirmed)
                    && confirmed == certificate.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);
            },token);
        }
        catch (Sesway.Remote.RemoteDesktopException failure) { throw Failure(failure); }
        await using (remote)
        {
            var view = OnMain(() => new RemoteView(remote,rdp.Screen != "window"));
            rdpViews[id] = view;
            try
            {
                connected();
                await loggedIn();
                try { await remote.Run(token); }
                catch (Sesway.Remote.RemoteDesktopException failure) { throw Failure(failure); }
            }
            finally
            {
                rdpViews.TryRemove(id,out _);
                OnMain(view.Close);
            }
        }
    }

    private RdpFailure Failure(Sesway.Remote.RemoteDesktopException failure) => failure.Kind switch
    {
        // Codes as the Windows client reports them: 2055 bad credentials, 516 no connection.
        Sesway.Remote.RemoteDesktopFailure.Certificate => new RdpFailure(0,0,"",certificate: true),
        Sesway.Remote.RemoteDesktopFailure.Logon => new RdpFailure(2055,0,host.Text("rdpClientLogon")),
        Sesway.Remote.RemoteDesktopFailure.Unreachable => new RdpFailure(516,0,host.Text("rdpClientUnreachable")),
        _ => new RdpFailure(0,0,failure.Message)
    };

    public void RemoteKeys(string id, string keys)
    {
        var view = rdpViews.GetValueOrDefault(id) ?? throw new InvalidOperationException();
        OnMain(() => view.Combination(keys));
    }

    // Menus and dialogs of the page cannot be cut out of the view, so the desktop steps aside
    // while one lies over it.
    public void Position(string id, int x, int y, int width, int height, IReadOnlyList<(int X,int Y,int Width,int Height)> over)
    {
        var covered = over.Count > 0;
        var views = rdpViews.ToArray();
        if (views.Length == 0) return;
        NSApplication.SharedApplication.BeginInvokeOnMainThread(() =>
        {
            foreach (var (key,view) in views)
            {
                var mine = key == id;
                view.Place(host.View,x,y,mine ? width : 0,mine ? height : 0,covered);
            }
        });
    }

    public void LaunchRdp(string content)
    {
        var app = OnMain(() => NSWorkspace.SharedWorkspace.UrlForApplication(WindowsApp) != null);
        var freerdp = app ? null : Pty.Find(["sdl-freerdp3","sdl-freerdp","xfreerdp3","xfreerdp"]);
        if (!app && freerdp == null)
        {
            OnMain(() =>
            {
                var alert = new NSAlert { MessageText = Texts.Get("noRdpClientTitle",host.Language), InformativeText = Texts.Get("noRdpClient",host.Language) };
                alert.AddButton(Texts.Get("openAppStore",host.Language));
                alert.AddButton(host.Text("close")).KeyEquivalent = "\u001b";
                if (alert.RunModal() == (nint)(long)NSAlertButtonReturn.First)
                    NSWorkspace.SharedWorkspace.OpenUrl(new NSUrl("macappstore://apps.apple.com/app/id1295203466"));
            });
            throw new OperationCanceledException();
        }
        var folder = MacFolders.Private(Path.Combine(local,"rdp"));
        foreach (var old in Directory.EnumerateFiles(folder,"*.rdp"))
            if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddMinutes(-5)) File.Delete(old);
        var temporary = Path.Combine(folder,Guid.NewGuid().ToString("N") + ".rdp");
        File.WriteAllText(temporary,content,new UTF8Encoding(false));
        File.SetUnixFileMode(temporary,UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var start = app ? new ProcessStartInfo("/usr/bin/open") : new ProcessStartInfo(freerdp!);
        start.UseShellExecute = false;
        if (app) foreach (var arg in new[] { "-b",WindowsApp }) start.ArgumentList.Add(arg);
        start.ArgumentList.Add(temporary);
        try
        {
            using var process = Process.Start(start) ?? throw new IOException();
            if (app) process.WaitForExit(10000);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
        // Give the client time to read the file before it is removed.
        _ = Task.Delay(TimeSpan.FromSeconds(60)).ContinueWith(_ => File.Delete(temporary),TaskScheduler.Default);
    }

    public void Reveal(string path)
    {
        if (!Path.Exists(path)) throw new FileNotFoundException();
        OnMain(() => NSWorkspace.SharedWorkspace.ActivateFileViewer([NSUrl.FromFilename(path)]));
    }

    public void Launch(string path) => OnMain(() => NSWorkspace.SharedWorkspace.OpenUrl(NSUrl.FromFilename(path)));
}
