using Sesway.Core;
using System.Security.Cryptography;
using Sesway.Ssh;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace Sesway.App;

internal sealed class Desktop(Window window, EmbeddedRdp rdp, PasswordSafe passwords, AppLock appLock) : IDesktop
{
    public byte[] ProtectSession(byte[] value) => ProtectedData.Protect(value,null,DataProtectionScope.CurrentUser);
    public byte[] UnprotectSession(byte[] value) => ProtectedData.Unprotect(value,null,DataProtectionScope.CurrentUser);
    public WslCatalog WslList() => WslDiscovery.Read();
    public Task<string> Resources() => LocalResources.Read();
    public PasswordSafe Passwords => passwords;
    // The embedded Windows client takes key combinations (EmbeddedRdp.SendKeys).
    public PlatformInfo Platform => new(RemoteKeys: true);
    public bool IsLocked => appLock.IsLocked;
    public void Lock() => appLock.Lock();
    public void Position(string id,int x,int y,int width,int height,IReadOnlyList<(int X,int Y,int Width,int Height)> over)
        => rdp.Position(id,x,y,width,height,[.. over.Select(r => new Rect(r.X,r.Y,r.Width,r.Height))]);
    public Task Embed(string id, Sesway.Core.Profile profile, RdpCredential credential, Action connected, CancellationToken token, Func<Task> loggedIn, Action<string> phase)
        => rdp.Run(id,profile,credential,connected,token,loggedIn,phase:phase);
    // Ctrl+Alt+Del, Win, Alt+Tab, Ctrl+Shift+Esc and PrintScreen for an embedded RDP session.
    public void RemoteKeys(string id,string keys)
    {
        if (!rdp.SendKeys(id,keys)) throw new InvalidOperationException();
    }

    // Same record as "Don't ask me again" in the Windows warning: the SHA-256 of the certificate
    // under the host name. The client compares it with the certificate on its own connection,
    // so a different certificate still fails.
    private const string RdpServers = @"Software\Microsoft\Terminal Server Client\Servers\";
    public void TrustRdp(string host,string sha256)
    {
        var hash = Convert.FromHexString(sha256);
        if (hash.Length != 32) throw new InvalidDataException();
        using var key = Registry.CurrentUser.CreateSubKey(RdpServers + Rdp.WindowsServerKey(host));
        key.SetValue("CertHash",hash,RegistryValueKind.Binary);
    }

    public void ForgetRdp(string host,string sha256)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RdpServers + Rdp.WindowsServerKey(host),true);
        if (key?.GetValue("CertHash") is byte[] saved && saved.AsSpan().SequenceEqual(Convert.FromHexString(sha256)))
            key.DeleteValue("CertHash",false);
    }

    private string Pick(FileDialog dialog) =>
        dialog.ShowDialog(window) == true ? dialog.FileName : throw new OperationCanceledException();

    public string OpenFile() => Pick(new OpenFileDialog());
    public string[] OpenFiles()
    {
        var dialog = new OpenFileDialog { Multiselect = true };
        Pick(dialog);
        return dialog.FileNames;
    }

    public string SaveFile(string name) => Pick(new SaveFileDialog { FileName = name, OverwritePrompt = true });

    public IReadOnlyList<(string Key, IReadOnlyDictionary<string,object> Values)> PuttySessions()
    {
        using var root = Registry.CurrentUser.OpenSubKey(@"Software\SimonTatham\PuTTY\Sessions");
        if (root == null) return [];
        List<(string,IReadOnlyDictionary<string,object>)> sessions = [];
        foreach (var name in root.GetSubKeyNames().Take(1000))
        {
            using var key = root.OpenSubKey(name);
            if (key == null) continue;
            Dictionary<string,object> values = [];
            foreach (var field in new[] { "HostName","PortNumber","UserName","Protocol","PublicKeyFile","PingIntervalSecs","ProxyMethod" })
                if (key.GetValue(field,null,RegistryValueOptions.DoNotExpandEnvironmentNames) is { } value) values[field] = value;
            sessions.Add((name,values));
        }
        return sessions;
    }

    private static readonly System.Net.Http.HttpClient github = new() { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1024 * 1024 };

    // Anonymous request with a fixed user agent. Nothing about this PC or its profiles is sent.
    public async Task<string?> LatestRelease(CancellationToken token)
    {
        using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, Release.Latest);
        request.Headers.UserAgent.ParseAdd("Sesway");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await github.SendAsync(request, token);
        return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(token) : null;
    }

    public void OpenRelease(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
    public string ReadClipboard() => Clipboard.GetText();
    public Sesway.Ssh.ITerminal StartShell(Sesway.Core.Profile profile, uint cols, uint rows) =>
        new ConPty(profile, cols, rows);

    public KeyVault Vault { get; } = new(
        Path.Combine(AppFolders.Local, "Keys"),
        bytes => ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser),
        bytes => ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser));

    public async Task Generate(string path, string algorithm, string comment)
    {
        if (File.Exists(path) || File.Exists(path + ".pub")) throw new IOException("exists");
        if (algorithm is not ("ed25519" or "3072" or "4096") || comment.Any(char.IsControl))
            throw new InvalidDataException();
        var executable = Path.Combine(Environment.SystemDirectory,"OpenSSH","ssh-keygen.exe");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = true,
            ArgumentList = { "-o", "-a", "64", "-f", path, "-C", comment, "-t", algorithm == "ed25519" ? "ed25519" : "rsa" }
        };
        if (algorithm != "ed25519")
        {
            start.ArgumentList.Add("-b");
            start.ArgumentList.Add(algorithm);
        }
        using var process = Process.Start(start) ?? throw new IOException();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new IOException();
    }

    public async Task NativeAction(string action, string? file)
    {
        if (action == "elevate")
        {
            var classic = Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
            using var shell = Process.Start(new ProcessStartInfo(classic)
            {
                UseShellExecute = true, Verb = "runas", Arguments = "-NoProfile",
                WorkingDirectory = Environment.SystemDirectory
            });
            return;
        }
        if (file == null || !File.Exists(file)) throw new InvalidDataException();
        var binary = action == "addAgent" ? "ssh-add.exe" : "ssh-keygen.exe";
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"OpenSSH",binary))
        {
            UseShellExecute = true
        };
        if (action == "changePhrase")
        {
            start.ArgumentList.Add("-p");
            start.ArgumentList.Add("-f");
        }
        start.ArgumentList.Add(file);
        using var process = Process.Start(start) ?? throw new IOException();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new IOException();
    }

    public void LaunchRdp(string content)
    {
        var client = Path.Combine(Environment.SystemDirectory, "mstsc.exe");
        if (!File.Exists(client)) throw new FileNotFoundException(null, "mstsc.exe");
        var folder = AppFolders.Local;
        var temporary = Path.Combine(folder, Guid.NewGuid() + ".rdp");
        var started = false;
        try
        {
            File.WriteAllText(temporary, content, Encoding.Unicode);
            using var process = Process.Start(new ProcessStartInfo(client)
            {
                UseShellExecute = false, ArgumentList = { temporary }
            }) ?? throw new IOException();
            started = true;
            try { process.WaitForInputIdle(10000); }
            catch (InvalidOperationException) { /* The client may already have exited. */ }
        }
        finally
        {
            if (started) Thread.Sleep(500);
            File.Delete(temporary);
        }
    }

    public Task<bool> PrepareUpdate(string file, string local, Func<string,string,Task<bool>> confirm, CancellationToken token)
        => OfflineInstaller.Prepare(file,local,confirm,token);

    public void Reveal(string path)
    {
        if (!Path.Exists(path)) throw new FileNotFoundException();
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
        using var process = Process.Start(new ProcessStartInfo(explorer)
        {
            UseShellExecute = false, Arguments = $"/select,\"{path}\""
        });
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd,uint affinity);
    private bool privacy;
    public bool CapturePrivacy(bool? enabled)
    {
        if (enabled is bool value)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10,0,19041) ||
                !SetWindowDisplayAffinity(new System.Windows.Interop.WindowInteropHelper(window).Handle,value ? 0x11u : 0u))
                throw new NotSupportedException();
            if (value)
                foreach (Window child in window.OwnedWindows.Cast<Window>().ToArray()) child.Close();
            privacy = value;
        }
        return privacy;
    }

    private System.Windows.Forms.NotifyIcon? tray;
    public void Alert(string text)
    {
        if (tray == null)
        {
            // The app's own icon in the notification area, shown only while an alert is on screen.
            var appIcon = Environment.ProcessPath is { } exe ? System.Drawing.Icon.ExtractAssociatedIcon(exe) : null;
            var icon = new System.Windows.Forms.NotifyIcon { Icon = appIcon ?? System.Drawing.SystemIcons.Application, Text = "Sesway" };
            icon.BalloonTipClosed += (_,_) => icon.Visible = false;
            icon.BalloonTipClicked += (_,_) => icon.Visible = false;
            window.Closed += (_,_) => icon.Dispose();
            tray = icon;
        }
        tray.Visible = true;
        tray.ShowBalloonTip(8000,"Sesway",text,System.Windows.Forms.ToolTipIcon.Warning);
    }

    public Task<bool> HelloConsent() => Hello.Verify(window);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
    private uint? copied;
    private void ClearSecret()
    {
        if (copied != null && copied == GetClipboardSequenceNumber()) Clipboard.Clear();
        copied = null;
    }

    public void CopySecret(string text)
    {
        var data = new DataObject();
        data.SetText(text);
        data.SetData("ExcludeClipboardContentFromMonitorProcessing",new MemoryStream(new byte[4]));
        Clipboard.SetDataObject(data,true);
        var stamp = GetClipboardSequenceNumber();
        copied = stamp;
        window.Closing -= OnClosing;
        window.Closing += OnClosing;
        appLock.Locking -= OnLock;
        appLock.Locking += OnLock;
        _ = Expire(stamp);
    }
    private async Task Expire(uint stamp)
    {
        await Task.Delay(TimeSpan.FromSeconds(20));
        for (var attempt=0; attempt<10 && stamp==copied; attempt++)
        {
            OnLock();
            if (stamp == copied) await Task.Delay(250);
        }
    }

    private void OnClosing(object? sender,System.ComponentModel.CancelEventArgs e) => OnLock();
    private void OnLock()
    {
        try { ClearSecret(); }
        catch (System.Runtime.InteropServices.COMException) { }
    }
    public void Copy(string text) => Clipboard.SetText(text);

    [System.Runtime.InteropServices.DllImport("shell32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,PreserveSig=false)]
    private static extern string SHGetKnownFolderPath([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid id,uint flags,IntPtr token);
    // The folder may be moved to another disk, so ask Windows instead of guessing %USERPROFILE%\Downloads.
    public string Downloads => SHGetKnownFolderPath(new("374DE290-123F-4565-9164-39C4925E467B"),0,IntPtr.Zero);

    // The mark of the web makes Office and other apps treat the copy as a file from the internet.
    public void Launch(string path)
    {
        try { File.WriteAllText(path + ":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n"); }
        catch (IOException) { /* FAT and some network disks have no alternate streams. */ }
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
    }
}
