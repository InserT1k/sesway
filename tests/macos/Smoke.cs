using System.Diagnostics;
using System.Text;
using AppKit;
using CoreGraphics;
using Foundation;
using Sesway.Core;
using WebKit;

namespace Sesway.Mac;

// Built only with -p:MacSmoke=true and run on a macOS runner in CI. Starts the real AppKit
// window, loads the real interface and checks the parts that differ from Windows and Linux.
internal static class Smoke
{
    private static Task<string> Eval(WKWebView view, string script)
    {
        var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        view.EvaluateJavaScript(script,(value,error) => result.TrySetResult(error != null ? "error: " + error.LocalizedDescription : value?.ToString() ?? ""));
        return result.Task;
    }

    public static async Task Run(Host host, WKWebView view, Store store, string local)
    {
        try { await Checks(host,view,store,local); }
        finally { KeyProtector.Remove(host.SmokeAccount); }
        Console.WriteLine("SMOKE PASS");
        Environment.Exit(0);
    }

    private static async Task Checks(Host host, WKWebView view, Store store, string local)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        // 1. The interface rendered and the bridge answered: the platform reply sets data-os.
        string os = "";
        while (!timeout.IsCancellationRequested)
        {
            os = await Eval(view,"document.querySelector('.launchers') ? document.documentElement.dataset.os || '' : ''");
            if (os.Length > 0 && !os.StartsWith("error")) break;
            await Task.Delay(250);
        }
        Check(os == "macos","interface and bridge (data-os=" + os + ")");
        // The IronRDP library for RDP in the tab is in the bundle and loads.
        Sesway.Remote.RemoteDesktop.CheckNative();
        Check(true,"IronRDP native library loads");
        Check(await Eval(view,"String(!!document.querySelector('.wslLauncher'))") == "false","WSL hidden on macOS");
        Check(await Eval(view,"typeof window.chrome.webview.postMessage") == "function","WebView2 bridge shim");
        var secure = await Eval(view,"String(window.isSecureContext) + ' ' + typeof crypto.randomUUID + ' ' + typeof crypto.subtle?.digest");
        Check(secure == "true function function","secure context for crypto (" + secure + ")");
        var padding = await Eval(view,"getComputedStyle(document.querySelector('header')).paddingLeft + ' ' + getComputedStyle(document.querySelector('header button.caption')).display");
        Check(padding == "84px none","header leaves room for the traffic lights (" + padding + ")");

        // 2. Clicks in the header reach the page, not the transparent title bar above it.
        var window = host.Window!;
        var frame = window.ContentView!.Frame;
        var root = window.ContentView.Superview!;
        // The page's own header decides where its middle is, so the two cannot drift apart.
        var middle = double.Parse(await Eval(view,"String(document.querySelector('header').offsetHeight / 2)"),System.Globalization.CultureInfo.InvariantCulture);
        foreach (var x in new[] { 300.0,frame.Width / 2,frame.Width - 60 })
        {
            var hit = root.HitTest(new CGPoint(x,frame.Height - middle));
            Check(hit != null && (hit == view || hit.IsDescendantOf(view)),"header click at x=" + x + " goes to the page (" + hit?.GetType().Name + ")");
        }
        var close = window.StandardWindowButton(NSWindowButton.CloseButton)!;
        var center = close.ConvertPointToView(new CGPoint(close.Bounds.Width / 2,close.Bounds.Height / 2),null);
        Check(Math.Abs(center.Y - (frame.Height - middle)) <= 1,"traffic lights centred in the header (y=" + center.Y + ")");

        // 3. Navigation away from the interface is refused.
        await Eval(view,"location.href = 'https://example.com/'; 'ok'");
        await Task.Delay(1000);
        Check(view.Url?.AbsoluteString == "sesway://app/index.html","navigation blocked (" + view.Url?.AbsoluteString + ")");

        // 4. Files outside the interface folder are not served.
        await Eval(view,"fetch('sesway://app/%2e%2e/licenses/LICENSE.txt').then(r => 'served ' + r.status, () => 'refused').then(v => window.smokeFetch = v); 'started'");
        var escaped = "";
        for (var i = 0; i < 40 && (escaped = await Eval(view,"String(window.smokeFetch ?? '')")).Length == 0; i++) await Task.Delay(100);
        Check(escaped.Length > 0 && !escaped.StartsWith("served 200"),"no path traversal (" + escaped + ")");

        // 5. Workspace is encrypted at rest with the Keychain key.
        store.Update(w => w with { Theme = w.Theme });
        var files = Directory.EnumerateFiles(local,"*",SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".jsonl") && !f.EndsWith("instance") && !f.EndsWith("key-backend")).ToArray();
        Check(files.Length > 0 && files.All(f => !File.ReadAllText(f).Contains("\"profiles\"")),"workspace encrypted");

        // 6. Local terminal: controlling terminal, TERM, signals and exit status.
        using var pty = new Pty("/bin/sh",["/bin/sh","-c","printf 'term=%s\\n' \"$TERM\"; tty; (: </dev/tty) && echo ctty=yes; echo dotnet=${DOTNET_ROOT:-none}; exit 3"],"/",80,24);
        var output = new StringBuilder();
        var reading = pty.Read(chunk => { output.Append(Encoding.UTF8.GetString(chunk)); return Task.CompletedTask; },timeout.Token);
        var status = await pty.Exited.WaitAsync(timeout.Token);
        await reading;
        var text = output.ToString().Trim().Replace("\r","").Replace('\n',' ');
        Check(text.Contains("term=xterm-256color") && text.Contains("/dev/ttys") && text.Contains("ctty=yes"),"pty (" + text + ")");
        Check(status >> 8 == 3,"pty exit status (" + status + ")");

        var shell = Pty.UserShell();
        Check(shell.StartsWith("/bin/") || shell.StartsWith("/usr/") || shell.StartsWith("/opt/"),"user shell from the account record (" + shell + ")");

        // 7. Dashboard counters for this Mac.
        var resources = await LocalResources.Read();
        Check(resources.Contains("cpu ") && resources.Contains("mem ") && resources.Contains("disk "),"local resources (" + resources.Replace('\n','|') + ")");

        // 8. Picture of the window for the pull request.
        var picture = Environment.GetEnvironmentVariable("SESWAY_SMOKE_SCREENSHOT");
        if (!string.IsNullOrEmpty(picture))
        {
            await Task.Delay(1500);
            using var capture = Process.Start("/usr/sbin/screencapture",["-x","-o","-l" + window.WindowNumber,picture]);
            capture?.WaitForExit(10000);
            Console.WriteLine("screenshot " + (File.Exists(picture) ? "saved" : "not saved"));
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
    }
}
