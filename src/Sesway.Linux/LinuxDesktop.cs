using System.Diagnostics;
using System.Text;
using Sesway.App;
using Sesway.Core;
using Sesway.Ssh;

namespace Sesway.Linux;

// IDesktop for Linux. Features with no Linux counterpart keep the interface defaults
// (NotSupportedException or "off"): Windows Hello, capture exclusion, the embedded Windows RDP
// client (replaced by IronRDP in RdpView), WSL and the MSI offline update.
internal sealed class LinuxDesktop(Host host, Gtk.ApplicationWindow window, Gtk.Overlay layer, PasswordSafe passwords, LockScreen lockScreen,
    KeyProtector keys, string local) : IDesktop
{
    public PlatformInfo Platform { get; } = new("linux",Wsl: false,Hello: false,CapturePrivacy: false,
        Elevate: false,OfflineUpdate: false,EmbeddedRdp: true,FileDrop: false,RemoteKeys: true);
    public byte[] ProtectSession(byte[] value) => keys.Protect(value);
    public byte[] UnprotectSession(byte[] value) => keys.Unprotect(value);
    public WslCatalog WslList() => new(false,[],"");
    public Task<string> Resources() => LocalResources.Read();
    public PasswordSafe Passwords => passwords;
    public bool IsLocked => lockScreen.IsLocked;
    public void Lock() => lockScreen.Lock();
    public KeyVault Vault { get; } = new(Path.Combine(local,"Keys"),keys.Protect,keys.Unprotect);

    // GTK file dialogs are asynchronous; the controller expects an answer, so the main loop
    // keeps running (and the window keeps painting) until the user picks a file.
    private static T Wait<T>(Task<T> task)
    {
        var context = GLib.MainContext.Default();
        while (!task.IsCompleted) context.Iteration(true);
        return task.GetAwaiter().GetResult();
    }

    private static string PathOf(Gio.File? file) =>
        file?.GetPath() is { } path ? path : throw new OperationCanceledException();

    private static Gtk.FileDialog Dialog()
    {
        var dialog = Gtk.FileDialog.New();
        dialog.SetModal(true);
        return dialog;
    }

    private static async Task<T> Picked<T>(Task<T> task)
    {
        try { return await task; }
        catch (GLib.GException) { throw new OperationCanceledException(); }
    }

    public string OpenFile() => PathOf(Wait(Picked(Dialog().OpenAsync(window))));

    public string[] OpenFiles()
    {
        var list = Wait(Picked(Dialog().OpenMultipleAsync(window))) ?? throw new OperationCanceledException();
        var files = new List<string>();
        for (uint i = 0; i < list.GetNItems(); i++)
            if (list.GetObject(i) is Gio.File file && file.GetPath() is { } path) files.Add(path);
        return files.Count > 0 ? [.. files] : throw new OperationCanceledException();
    }

    public string SaveFile(string name)
    {
        var dialog = Dialog();
        dialog.SetInitialName(name);
        return PathOf(Wait(Picked(dialog.SaveAsync(window))));
    }

    // PuTTY for Linux keeps one file per session in ~/.putty/sessions, "Key=Value" per line.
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
        Gio.AppInfoHelper.LaunchDefaultForUri(url,null);
    }

    private static Gdk.Clipboard Clipboard => Gdk.Display.GetDefault()!.GetClipboard();
    public string ReadClipboard() => Wait(Clipboard.ReadTextAsync()) ?? "";
    public void Copy(string text) => Clipboard.SetText(text);

    // The secret is removed again after 20 seconds or when Sesway locks or closes.
    private string? secret;
    public void CopySecret(string text)
    {
        Clipboard.SetText(text);
        secret = text;
        lockScreen.Locking -= ClearSecret;
        lockScreen.Locking += ClearSecret;
        window.OnCloseRequest -= ClearOnClose;
        window.OnCloseRequest += ClearOnClose;
        var copied = text;
        GLib.Functions.TimeoutAddSeconds(GLib.Constants.PRIORITY_DEFAULT,20,() =>
        {
            if (ReferenceEquals(secret,copied)) ClearSecret();
            return false;
        });
    }

    private bool ClearOnClose(Gtk.Window sender, EventArgs args)
    {
        ClearSecret();
        return false;
    }

    private void ClearSecret()
    {
        // Only clear what Sesway itself still owns; never wipe something the user copied later.
        if (secret != null && Clipboard.IsLocal()) Clipboard.SetContent(null);
        secret = null;
    }

    public void Alert(string text)
    {
        var notification = Gio.Notification.New("Sesway");
        notification.SetBody(text);
        notification.SetPriority(Gio.NotificationPriority.High);
        window.GetApplication()?.SendNotification("alert",notification);
    }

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

    public void LaunchRdp(string content)
    {
        // FreeRDP reads .rdp files directly; Remmina opens them with its RDP plugin.
        string[][] clients = [["xfreerdp3"],["sdl-freerdp3"],["xfreerdp"],["remmina","-c"]];
        var found = clients.Select(c => (Path: Pty.Find([c[0]]),Args: c[1..])).FirstOrDefault(c => c.Path != null);
        if (found.Path == null) throw new FileNotFoundException(null,"freerdp");
        var folder = LinuxFolders.Private(Path.Combine(local,"rdp"));
        if (Path.GetFileName(found.Path) == "remmina")
        {
            // Remmina asks for the password and the certificate in its own windows.
            var temporary = Path.Combine(folder,Guid.NewGuid().ToString("N") + ".rdp");
            File.WriteAllText(temporary,content,new UTF8Encoding(false));
            File.SetUnixFileMode(temporary,UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var start = new ProcessStartInfo(found.Path) { UseShellExecute = false };
            foreach (var arg in found.Args) start.ArgumentList.Add(arg);
            start.ArgumentList.Add(temporary);
            try
            {
                using var process = Process.Start(start) ?? throw new IOException();
                // Give the client time to read the file before it is removed.
                process.WaitForExit(3000);
            }
            finally { File.Delete(temporary); }
            return;
        }
        // FreeRDP asks for the password and the certificate decision on its terminal. Started from
        // the desktop it has none, and started from a shell it asked there, in the wrong window.
        // It runs on a private pseudo-terminal instead and Sesway answers each prompt with its own
        // dialog. The password goes only to FreeRDP: never to a file, a command line or a log.
        _ = FreeRdpSession.Start(found.Path,content,FreeRdpWindow(Path.GetFileName(found.Path),content),folder,
            new RdpPrompts(host.Text,host.Secret,host.Ask));
    }

    // FreeRDP in full screen grabs the keyboard and has no title bar, so a user who has never
    // heard of Ctrl+Alt+Enter cannot minimise it, leave it or reach the Windows taskbar.
    // "Full screen" therefore opens a large resizable window whose remote desktop follows
    // the window size; Ctrl+Alt+Enter still switches to full screen. The X11 client shows its
    // bar with minimise, window and close buttons whenever it is in full screen (also "multi").
    private static string[] FreeRdpWindow(string client, string rdp)
    {
        var args = new List<string>();
        var multi = rdp.Contains("use multimon:i:1",StringComparison.Ordinal);
        if (!multi)
        {
            if (rdp.Contains("screen mode id:i:2",StringComparison.Ordinal)) args.AddRange(["-f","/size:90%"]);
            args.Add("/dynamic-resolution");
        }
        if (client is "xfreerdp3" or "xfreerdp") args.Add("/floatbar:sticky:off,default:visible,show:fullscreen");
        return [.. args];
    }

    // Certificates the user confirmed in Sesway for a host, by SHA-256 (see Controller.CheckRdp).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> trustedRdp = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,RdpView> rdpViews = new();
    internal RdpView? View(string id) => rdpViews.GetValueOrDefault(id);

    public void TrustRdp(string host,string sha256) => trustedRdp[host] = sha256.ToUpperInvariant();
    public void ForgetRdp(string host,string sha256) => trustedRdp.TryRemove(KeyValuePair.Create(host,sha256.ToUpperInvariant()));

    // RDP in the tab through IronRDP. The server certificate must be one the system trusts for this
    // host name, or the exact certificate the user confirmed in Sesway (guarded credential).
    public async Task Embed(string id, Profile profile, RdpCredential credential, Action connected, CancellationToken token,
        Func<Task> loggedIn, Action<string> phase)
    {
        var rdp = profile.Rdp ?? throw new InvalidDataException();
        var (domain,user) = rdp.Identity(profile.User);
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
            var view = await OnMain(() => new RdpView(layer,remote,rdp.Screen != "window"));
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
                await OnMain(() => { view.Dispose(); return 0; });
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

    private static Task<T> OnMain<T>(Func<T> action)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_DEFAULT,() =>
        {
            try { done.TrySetResult(action()); }
            catch (Exception error) { done.TrySetException(error); }
            return false;
        });
        return done.Task;
    }

    public void RemoteKeys(string id, string keys)
    {
        var view = rdpViews.GetValueOrDefault(id) ?? throw new InvalidOperationException();
        view.Combination(keys);
    }

    public void Position(string id, int x, int y, int width, int height, IReadOnlyList<(int X,int Y,int Width,int Height)> over)
    {
        // Menus and dialogs of the page cannot be cut out of a GTK widget, so the desktop steps
        // aside while one lies over it.
        var covered = over.Count > 0;
        foreach (var (key,view) in rdpViews)
        {
            var mine = key == id;
            GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_DEFAULT,() =>
            {
                view.Place(x,y,mine ? width : 0,mine ? height : 0,covered);
                return false;
            });
        }
    }

    public void Reveal(string path)
    {
        if (!Path.Exists(path)) throw new FileNotFoundException();
        var folder = Gio.FileHelper.NewForPath(Path.GetDirectoryName(path)!);
        Gio.AppInfoHelper.LaunchDefaultForUri(folder.GetUri(),null);
    }

    // The folder has a localized name on many desktops, so take it from the XDG settings.
    public string Downloads => GLib.Functions.GetUserSpecialDir(GLib.UserDirectory.DirectoryDownload) is { Length: > 0 } folder
        ? folder : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");

    public void Launch(string path) => Gio.AppInfoHelper.LaunchDefaultForUri(Gio.FileHelper.NewForPath(path).GetUri(),null);
}
