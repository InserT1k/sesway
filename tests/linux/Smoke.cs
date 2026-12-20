using System.Text;
using Sesway.Core;
using Sesway.App;

namespace Sesway.Linux;

// Built only with -p:LinuxSmoke=true and run under Xvfb in CI. Starts the real GTK window,
// loads the real interface and checks the parts that differ from Windows.
internal static class Smoke
{
    private static async Task<string> Eval(WebKit.WebView view, string script) =>
        (await view.EvaluateJavascriptAsync(script)).ToString();

    public static async Task Run(Host host, WebKit.WebView view, Store store, string local)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        // 1. The interface rendered and the bridge answered: the platform reply sets data-os.
        string os = "";
        while (!timeout.IsCancellationRequested)
        {
            try
            {
                os = await Eval(view,"document.querySelector('.launchers') ? document.documentElement.dataset.os || '' : ''");
                if (os.Length > 0) break;
            }
            catch (GLib.GException) { }
            await Task.Delay(250);
        }
        Check(os == "linux","interface and bridge (data-os=" + os + ")");
        Check(await Eval(view,"String(!!document.querySelector('.wslLauncher'))") == "false","WSL hidden on Linux");
        Check(await Eval(view,"typeof window.chrome.webview.postMessage") == "function","WebView2 bridge shim");
        var text = await Eval(view,"import('./ui.js').then(m => window.smokeText = m.t('external')); 'ok'");
        for (var i = 0; i < 20 && (text = await Eval(view,"String(window.smokeText ?? '')")) == ""; i++) await Task.Delay(100);
        Check(text.Contains("FreeRDP") && !text.Contains("mstsc"),"Linux texts (" + text + ")");

        // 2. Navigation away from the interface is refused.
        await Eval(view,"location.href = 'https://example.com/'; 'ok'");
        await Task.Delay(1000);
        Check(view.GetUri() == "sesway://app/index.html","navigation blocked (" + view.GetUri() + ")");

        // 3. Files outside the interface folder are not served.
        await Eval(view,"fetch('sesway://app/%2e%2e/licenses/LICENSE.txt').then(r => 'served ' + r.status, () => 'refused').then(v => window.smokeFetch = v); 'started'");
        var escaped = "";
        for (var i = 0; i < 40 && (escaped = await Eval(view,"String(window.smokeFetch ?? '')")).Length == 0; i++) await Task.Delay(100);
        Check(escaped.Length > 0 && !escaped.StartsWith("served 200"),"no path traversal (" + escaped + ")");

        // 4. Workspace is encrypted at rest with the keyring key.
        store.Update(w => w with { Theme = w.Theme });
        var files = Directory.EnumerateFiles(local,"*",SearchOption.AllDirectories)
            .Where(f => !f.Contains("/web") && !f.EndsWith(".jsonl") && !f.EndsWith("instance") && !f.EndsWith("key-backend")).ToArray();
        Check(files.Length > 0 && files.All(f => !File.ReadAllText(f).Contains("\"profiles\"")),"workspace encrypted");

        // 5. Local terminal: controlling terminal, TERM and exit status.
        using var pty = new Pty("/bin/sh",["/bin/sh","-c","printf 'term=%s\\n' \"$TERM\"; tty; exit 3"],"/",80,24);
        var output = new StringBuilder();
        var reading = pty.Read(chunk => { output.Append(Encoding.UTF8.GetString(chunk)); return Task.CompletedTask; },timeout.Token);
        var status = await pty.Exited.WaitAsync(timeout.Token);
        await reading;
        Check(output.ToString().Contains("term=xterm-256color") && output.ToString().Contains("/dev/pts/"),"pty (" + output.ToString().Trim().Replace('\n',' ') + ")");
        Check(status >> 8 == 3,"pty exit status");
        // Owner check for the machine policy (statx, same layout on x64 and arm64).
        var mine = Path.Combine(local,"owner-check");
        File.WriteAllText(mine,"");
        Check(Native.Owner("/etc/passwd") == 0 && Native.Owner(mine) == getuid(),"file owner (statx)");

        // 6. The user's own shell for the local profile.
        var localProfile = new Profile("local","localhost","shell",PowerShell: new PowerShellOptions(Shell: "system"));
        using (var shell = Pty.Shell(localProfile,80,24))
        {
            var seen = new StringBuilder();
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var echo = shell.Read(chunk => { seen.Append(Encoding.UTF8.GetString(chunk)); return Task.CompletedTask; },stop.Token);
            shell.Write("echo smoke-$((6*7))\nexit\n");
            await shell.Exited.WaitAsync(stop.Token);
            await echo;
            Check(seen.ToString().Contains("smoke-42"),"user shell (" + shell.Algorithms + ")");
        }

        // 7. A file dropped on the window reaches the page as a drop event at that point.
        await Eval(view,"window.addEventListener('drop', e => window.smokeDrop = e.dataTransfer.files.length + ':' + e.dataTransfer.files[0].name, { capture: true, once: true }); window.__seswayDropAt(20, 20, ['report.txt']); 'ok'");
        Check(await Eval(view,"String(window.smokeDrop)") == "1:report.txt","file drop forwarded to the page");

        // 7c. VNC in a tab (before the lock below): noVNC loads as a module from the app scheme,
        //     signs in to a real Xvnc and draws its screen.
        if (File.Exists("/usr/bin/Xvnc") && File.Exists("/usr/bin/vncpasswd")) await Vnc(view,local);
        else Console.WriteLine("SKIP vnc (no Xvnc)");

        // 7b. RDP in the tab (IronRDP) against FreeRDP's shadow server on this same display
        //     (before step 8, which locks the window).
        if (System.IO.File.Exists("/usr/bin/freerdp-shadow-cli3")) await EmbeddedRdp(host,timeout.Token);
        else Console.WriteLine("SKIP embedded rdp (no freerdp-shadow-cli3)");

        // 8. The desktop locking its screen locks Sesway.
        await Task.Run(() => host.Safe.Configure("",Guid.NewGuid().ToString()));
        using (var emit = System.Diagnostics.Process.Start("gdbus",["emit","--session","--object-path","/org/freedesktop/ScreenSaver",
            "--signal","org.freedesktop.ScreenSaver.ActiveChanged","true"])!)
            await emit.WaitForExitAsync(timeout.Token);
        for (var i = 0; i < 40 && !host.Locker.IsLocked; i++) await Task.Delay(100);
        Check(host.Locker.IsLocked && host.Safe.Locked && !view.GetVisible(),"locks with the desktop screen lock");

        // 9. SSH and SFTP through SSH.NET against a throwaway sshd on loopback: checks that the
        //    trimmed build kept the cryptography and reflection SSH needs.
        if (File.Exists("/usr/sbin/sshd")) await Ssh();
        else Console.WriteLine("SKIP ssh (no /usr/sbin/sshd)");

        // 10. FreeRDP prompts become Sesway dialogs: a stand-in client asks the certificate question
        //     and the password on its terminal, then fails the sign-in like a real server would.
        await FreeRdp(local,timeout.Token);

        Console.WriteLine("SMOKE PASS");
        Environment.Exit(0);
    }

    private static async Task FreeRdp(string local, CancellationToken token)
    {
        var folder = LinuxFolders.Private(Path.Combine(local,"rdp-smoke"));
        var client = Path.Combine(folder,"fake-freerdp");
        var result = Path.Combine(folder,"answers");
        File.WriteAllText(client,$$"""
            #!/bin/bash
            echo '[09:55:30:674] [1:2] [WARN][com.freerdp.client.x11] - [load_map_from_xkbfile]: keycode: 0x08 -> no RDP scancode found'
            printf 'Certificate details for rdp.test:3389 (RDP-Server):\n\tCommon Name: rdp.test\n\tSubject:     CN = rdp.test\n\tIssuer:      CN = rdp.test\n\tThumbprint:  aa:bb:cc\n'
            printf 'The above X.509 certificate could not be verified.\nDo you trust the above certificate? (Y/T/N) '
            read -r trust
            stty -echo; printf 'Password:        '; read -r password; stty echo; echo
            user=$(grep -a '^username:s:' "$1" | tr -d '\r')
            printf '%s|%s|%s|%s' "$trust" "$password" "$user" "$2" > '{{result}}'
            echo '[09:55:31:000] [1:2] [ERROR][com.freerdp.core] - [freerdp_set_last_error_ex]: ERRCONNECT_LOGON_FAILURE [0x00020014]'
            exit 1
            """.Replace("\r\n","\n"));
        File.SetUnixFileMode(client,UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var asked = new List<string>();
        var secrets = new List<string>();
        var prompts = new RdpPrompts(key => key,
            prompt => { secrets.Add(prompt); return Task.FromResult<string?>("smoke-pass"); },
            (heading,body,_,_) => { asked.Add(heading + "\n" + body); return Task.FromResult(true); });
        var profile = new Profile("rdp","rdp.test",@"LAB\tester",3389,Rdp: new Rdp());
        var rdp = profile.Rdp!.Render(profile);
        await FreeRdpSession.Start(client,rdp,["/dynamic-resolution"],folder,prompts).WaitAsync(token);
        var answers = File.ReadAllText(result);
        Check(answers == @"Y|smoke-pass|username:s:LAB\tester|/dynamic-resolution","FreeRDP prompts answered (" + answers.Replace("smoke-pass","***") + ")");
        Check(asked.Count == 2 && asked[0].StartsWith("rdpCertificate\nrdpClientUnverified") && asked[0].Contains("rdpFingerprint: aa:bb:cc")
            && asked[1] == "rdpClientTitle\nrdpClientLogon","FreeRDP certificate and error dialogs (" + string.Join(" / ",asked).Replace('\n',' ') + ")");
        Check(secrets.SequenceEqual([@"rdpClientPassword"]),"FreeRDP password dialog");
        Check(!Directory.EnumerateFiles(folder,"*.rdp").Any(),"FreeRDP .rdp file removed");
    }

    private static async Task Vnc(WebKit.WebView view, string local)
    {
        var folder = LinuxFolders.Private(Path.Combine(local,"vnc-smoke"));
        var secret = Guid.NewGuid().ToString("N")[..8];
        var passwd = Path.Combine(folder,"passwd");
        using (var make = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("vncpasswd",["-f"])
            { RedirectStandardInput = true, RedirectStandardOutput = true })!)
        {
            await make.StandardInput.WriteLineAsync(secret);
            make.StandardInput.Close();
            await using var file = File.Create(passwd);
            await make.StandardOutput.BaseStream.CopyToAsync(file);
            await make.WaitForExitAsync();
        }
        var port = 5960 + Random.Shared.Next(30);
        using var server = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/bin/Xvnc",[":" + (port - 5900),
            "-rfbport",port.ToString(),"-localhost","yes","-geometry","800x600","-SecurityTypes","VncAuth","-PasswordFile",passwd])
            { RedirectStandardOutput = true, RedirectStandardError = true })!;
        // Keep the server's own log out of the smoke output.
        server.OutputDataReceived += (_,_) => { };
        server.ErrorDataReceived += (_,_) => { };
        server.BeginOutputReadLine();
        server.BeginErrorReadLine();
        try
        {
            await Task.Delay(1500);
            // The tab is opened the same way the profile list opens it; the password goes through the sign-in dialog.
            await Eval(view,"document.querySelector('dialog[open]')?.close(); import('./sessions.js').then(m => m.openTab({name:'vnc',host:'127.0.0.1',port:" + port + ",user:'',vnc:{}})); 'ok'");
            var asked = "";
            for (var i = 0; i < 50 && (asked = await Eval(view,"String(!!document.querySelector('dialog[open] input[type=password]'))")) != "true"; i++) await Task.Delay(100);
            Check(asked == "true","VNC password dialog");
            await Eval(view,"(() => { const field = document.querySelector('dialog[open] input[type=password]'); field.value = '" + secret + "'; document.querySelector('dialog[open] button.primary').click(); return 'ok'; })()");
            var width = "";
            for (var i = 0; i < 100 && (width = await Eval(view,"String(document.querySelector('.pane.current .vncScreen canvas')?.width ?? '')")) != "800"; i++) await Task.Delay(100);
            Check(width == "800","VNC screen drawn (canvas width " + width + ")");
        }
        finally { server.Kill(); }
    }

    private static async Task EmbeddedRdp(Host host, CancellationToken token)
    {
        // A server may send Demand Active in the middle of a session; the client must start a new
        // activation for it instead of ending the session.
        static byte[] Share(ushort type) => [3,0,0,21, 2,0xF0,0x80, 0x68,0,1,3,0xEB,0x70, 8, 8,0,(byte)type,0, 0xEA,3,0,0];
        Check(Sesway.Remote.RemoteDesktop.IsDemandActive(Share(0x11)) && !Sesway.Remote.RemoteDesktop.IsDemandActive(Share(0x16))
            && !Sesway.Remote.RemoteDesktop.IsDemandActive(Share(0x17)) && !Sesway.Remote.RemoteDesktop.IsDemandActive([0x04,0x80,0x05]),
            "rdp mid-session Demand Active recognised");
        using var server = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/bin/freerdp-shadow-cli3",
            ["/port:13389","-auth","/sec:tls"]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        try
        {
            var profile = new Profile("shadow","127.0.0.1","tester",13389,Rdp: new Rdp(Width: 800,Height: 600,Clipboard: true));
            RdpCertificate? certificate = null;
            for (var i = 0; i < 40 && certificate == null; i++)
            {
                await Task.Delay(250,token);
                try { certificate = await RdpCertificate.Inspect(profile,token); }
                catch (Exception) { }
            }
            Check(certificate != null,"rdp certificate inspected");
            var desktop = host.Desktop;
            // A certificate nobody confirmed is refused before any credential is sent.
            var refused = false;
            try { await desktop.Embed("rdp-refused",profile,RdpCredential.OnServer(false,true),() => { },token,() => Task.CompletedTask,_ => { }); }
            catch (RdpFailure failure) { refused = failure.Certificate; }
            Check(refused,"rdp unconfirmed certificate refused");
            desktop.TrustRdp(profile.Host,certificate!.Sha256);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            var online = new TaskCompletionSource();
            var session = desktop.Embed("rdp-smoke",profile,RdpCredential.OnServer(false,true),() => online.TrySetResult(),stop.Token,
                () => Task.CompletedTask,_ => { });
            await online.Task.WaitAsync(TimeSpan.FromSeconds(20),token);
            desktop.Position("rdp-smoke",40,80,640,400,[]);
            RdpView? view = null;
            for (var i = 0; i < 100 && (view = desktop.View("rdp-smoke")) is not { Painted: > 0, Visible: true }; i++) await Task.Delay(100,token);
            if (session.IsCompleted)
            {
                // The session ended on its own: show why.
                try { await session; Console.WriteLine("rdp session ended normally"); }
                catch (Exception error) { Console.WriteLine("rdp session ended: " + error); }
            }
            await Task.Delay(1500,token);
            if (Environment.GetEnvironmentVariable("SESWAY_SMOKE_SHOT") is { Length: > 0 } shot)
                System.Diagnostics.Process.Start("import",["-window","root",shot])!.WaitForExit();
            Check(view is { Painted: > 0, Visible: true },"rdp desktop drawn in the window (" + view?.Painted + " frames)");
            Check(view!.Size == (640,400),"rdp desktop placed at the tab size (" + view.Size + ")");
            desktop.RemoteKeys("rdp-smoke","ctrlShiftEsc");
            desktop.Position("rdp-smoke",40,80,640,400,[(100,100,50,50)]);
            await Task.Delay(300,token);
            Check(!view.Visible,"rdp desktop steps aside for a menu");
            stop.Cancel();
            try { await session.WaitAsync(TimeSpan.FromSeconds(10),token); }
            catch (OperationCanceledException) { }
            Check(desktop.View("rdp-smoke") == null,"rdp view removed after the session");
        }
        finally
        {
            try { server.Kill(); }
            catch (InvalidOperationException) { }
        }
    }

    private static async Task Ssh()
    {
        var dir = LinuxFolders.Private(Path.Combine(Path.GetTempPath(),"sesway-sshd-" + Guid.NewGuid().ToString("N")));
        foreach (var name in new[] { "host","client" })
            using (var keygen = System.Diagnostics.Process.Start("ssh-keygen",["-q","-t","ed25519","-N","","-f",Path.Combine(dir,name)])!)
                await keygen.WaitForExitAsync();
        File.Copy(Path.Combine(dir,"client.pub"),Path.Combine(dir,"authorized_keys"));
        var port = 22000 + Random.Shared.Next(1000);
        File.WriteAllText(Path.Combine(dir,"sshd_config"),
            $"ListenAddress 127.0.0.1\nPort {port}\nHostKey {dir}/host\nAuthorizedKeysFile {dir}/authorized_keys\n" +
            $"PidFile {dir}/pid\nStrictModes no\nUsePAM no\nPasswordAuthentication no\nSubsystem sftp internal-sftp\n");
        using var sshd = System.Diagnostics.Process.Start("/usr/sbin/sshd",["-D","-e","-f",Path.Combine(dir,"sshd_config")])!;
        try
        {
            await Task.Delay(1000);
            using var key = new Renci.SshNet.PrivateKeyFile(Path.Combine(dir,"client"));
            var info = new Renci.SshNet.ConnectionInfo("127.0.0.1",port,Environment.UserName,new Renci.SshNet.PrivateKeyAuthenticationMethod(Environment.UserName,key));
            using (var ssh = new Renci.SshNet.SshClient(info))
            {
                await ssh.ConnectAsync(CancellationToken.None);
                Check(ssh.RunCommand("echo ssh-$((6*7))").Result.Trim() == "ssh-42","ssh command");
            }
            using var sftp = new Renci.SshNet.SftpClient(info);
            await sftp.ConnectAsync(CancellationToken.None);
            using (var upload = new MemoryStream("sftp works"u8.ToArray())) sftp.UploadFile(upload,Path.Combine(dir,"up.txt"));
            Check(sftp.ReadAllText(Path.Combine(dir,"up.txt")) == "sftp works","sftp upload and read");
        }
        finally
        {
            sshd.Kill();
            Directory.Delete(dir,true);
        }
    }

    [System.Runtime.InteropServices.DllImport("libc")] private static extern uint getuid();

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
    }
}
