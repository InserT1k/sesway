using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Sesway.Core;

namespace Sesway.App;

// Same shape as the class in Controller.cs, which this check does not compile.
internal sealed class RdpFailure(int reason,int extended,string description,bool timeout = false,bool certificate = false) : IOException("rdpFailed")
{
    public bool Certificate { get; } = certificate;
    public int Reason { get; } = reason;
    public int Extended { get; } = extended;
    public string Detail { get; } = description;
    public bool Timeout { get; } = timeout;
}

// CI only, loopback only. The servers come from servers.sh in WSL; the Windows case signs in to
// the runner itself with a throwaway local account created by the workflow.
internal static class Program
{
    private static readonly List<string> Lines = [];
    private static string report = "";

    private static void Log(string line)
    {
        Lines.Add(line);
        File.WriteAllLines(Path.Combine(report,"result.txt"),Lines);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        report = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(report);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var root = new Grid();
        root.Children.Add(new Border());
        var window = new Window
        {
            Title = "Sesway RDP check", Width = 1100, Height = 820, Left = 10, Top = 10,
            WindowStartupLocation = WindowStartupLocation.Manual, Content = root
        };
        int code = 1;
        window.Loaded += async (_,_) =>
        {
            try { code = await Checks(new EmbeddedRdp(root),window) ? 0 : 1; }
            catch (Exception e) { Log("check error " + e); }
            finally { app.Shutdown(); }
        };
        window.Show();
        app.Run();
        return code;
    }

    private sealed record Result(double Connected,double LoggedIn,string Outcome,string Phases,string Dialogs,string Keys);

    private static async Task<bool> Checks(EmbeddedRdp rdp,Window window)
    {
        bool ok = true;
        void Expect(string name,bool condition)
        {
            Log((condition ? "PASS " : "FAIL ") + name);
            ok &= condition;
        }

        // xrdp reports no sign-in. The session must count as connected and end normally when
        // the desktop logs out (after 25 s), not time out or report a certificate problem.
        var xrdp = await Case(rdp,window,"xrdp","127.0.0.1",3390,"tester","Test-pass1",hold:60);
        Expect("xrdp connects without a sign-in report",xrdp.Connected is > 0 and < 20 && xrdp.LoggedIn < 0);
        Expect("xrdp logout ends the session normally",xrdp.Outcome == "ended");

        // The FreeRDP server needs NLA like GNOME Remote Desktop and reports no sign-in either.
        var nla = await Case(rdp,window,"nla","127.0.0.1",3391,"tester","Test-pass1",keys:true);
        Expect("NLA server connects without a sign-in report",nla.Connected is > 0 and < 20 && nla.LoggedIn < 0);
        Expect("NLA session closes cleanly",nla.Outcome == "cancelled");
        Expect("key combinations reach the session",nla.Keys == "sent");

        // A wrong password comes back to Sesway at once instead of a Windows credentials window.
        var wrong = await Case(rdp,window,"nla-wrong-password","127.0.0.1",3391,"tester","wrong-password");
        Expect("wrong password is reported as 2055",wrong.Outcome.StartsWith("failure 2055 ") && wrong.Connected < 0);
        Expect("no Windows window is left open",wrong.Dialogs.Length == 0 && !Process.GetProcessesByName("CredentialUIBroker").Any());

        // A certificate other than the confirmed one is refused without showing the Windows warning.
        var changed = await Case(rdp,window,"xrdp-other-certificate","127.0.0.1",3390,"tester","Test-pass1",otherCertificate:true);
        Expect("other certificate is refused",changed.Outcome.Contains("certificate=True") && changed.Connected < 0);
        Expect("no certificate warning is left open",changed.Dialogs.Length == 0);

        var account = Environment.GetEnvironmentVariable("SESWAY_WINDOWS_USER");
        var password = Environment.GetEnvironmentVariable("SESWAY_WINDOWS_PASSWORD");
        if (!string.IsNullOrEmpty(account) && !string.IsNullOrEmpty(password))
        {
            // Windows still reports the sign-in, so a remembered password is saved only after it.
            var windows = await Case(rdp,window,"windows","127.0.0.2",3389,account,password,keys:true,signIn:true);
            Expect("Windows reports the sign-in",windows.LoggedIn > 0 && windows.Connected > 0);
            Expect("Windows session closes cleanly",windows.Outcome == "cancelled");
        }
        return ok;
    }

    private static async Task<Result> Case(EmbeddedRdp rdp,Window window,string name,string host,int port,string user,string password,
        int hold = 0,bool keys = false,bool otherCertificate = false,bool signIn = false)
    {
        var profile = new Profile(name,host,user,port,Rdp:new Rdp());
        var certificate = await RdpCertificate.Inspect(profile,CancellationToken.None)
            ?? throw new InvalidOperationException(name + ": no certificate");
        Log($"{name}: certificate '{certificate.Name}' trusted={certificate.Trusted}");
        // What Desktop.TrustRdp records after the operator confirms the certificate in Sesway.
        var hash = Convert.FromHexString(certificate.Sha256);
        if (otherCertificate) hash[0] ^= 0xff;
        using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Terminal Server Client\Servers\" + Rdp.WindowsServerKey(host)))
            key.SetValue("CertHash",hash,RegistryValueKind.Binary);

        var clock = Stopwatch.StartNew();
        double connected = -1, loggedIn = -1;
        var phases = new List<string>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(200));
        rdp.Position(name,0,0,1060,740);
        var run = rdp.Run(name,profile,RdpCredential.Stored(password,guarded:true),() => connected = clock.Elapsed.TotalSeconds,stop.Token,
            () => { loggedIn = clock.Elapsed.TotalSeconds; return Task.CompletedTask; },phase:phases.Add);
        var until = DateTime.UtcNow.AddSeconds(signIn ? 150 : 40);
        while (!run.IsCompleted && DateTime.UtcNow < until && (connected < 0 || signIn && loggedIn < 0)) await Task.Delay(250);
        string keyResult = "";
        if (!run.IsCompleted && connected >= 0)
        {
            await Task.Delay(3000);
            Shot(window,name);
            if (keys)
            {
                keyResult = rdp.SendKeys(name,"ctrlAltDel") ? "sent" : "refused";
                await Task.Delay(3000);
                Shot(window,name + "-ctrl-alt-del");
                rdp.SendKeys(name,"altTab");
                rdp.SendKeys(name,"win");
                await Task.Delay(1000);
            }
            if (hold > 0) await Task.WhenAny(run,Task.Delay(hold * 1000));
        }
        if (!run.IsCompleted) stop.Cancel();
        string outcome;
        try
        {
            await run;
            outcome = "ended";
        }
        catch (OperationCanceledException) { outcome = "cancelled"; }
        catch (RdpFailure f) { outcome = $"failure {f.Reason} certificate={f.Certificate} timeout={f.Timeout} '{f.Detail}'"; }
        catch (Exception e) { outcome = e.GetType().Name + " " + e.Message; }
        await Task.Delay(500);
        var result = new Result(connected,loggedIn,outcome,string.Join(">",phases),Dialogs(),keyResult);
        Log($"{name}: {result}");
        return result;
    }

    private static void Shot(Window window,string name)
    {
        var scale = PresentationSource.FromVisual(window)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        int x = (int)(window.Left * scale), y = (int)(window.Top * scale);
        int width = (int)(window.ActualWidth * scale), height = (int)(window.ActualHeight * scale);
        using var picture = new Bitmap(Math.Max(1,width),Math.Max(1,height));
        using (var g = Graphics.FromImage(picture)) g.CopyFromScreen(x,y,0,0,picture.Size);
        picture.Save(Path.Combine(report,name + ".png"),ImageFormat.Png);
    }

    private delegate bool Visitor(IntPtr window,IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor visit,IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out int process);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll",CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window,StringBuilder name,int length);
    [DllImport("user32.dll",CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window,StringBuilder text,int length);

    // Visible standard dialogs of this process, such as the Windows certificate warning.
    private static string Dialogs()
    {
        var found = new List<string>();
        EnumWindows((handle,_) =>
        {
            GetWindowThreadProcessId(handle,out var process);
            var name = new StringBuilder(32);
            GetClassName(handle,name,name.Capacity);
            if (process == Environment.ProcessId && IsWindowVisible(handle) && name.ToString() == "#32770")
            {
                var text = new StringBuilder(200);
                GetWindowText(handle,text,text.Capacity);
                found.Add(text.ToString());
            }
            return true;
        },IntPtr.Zero);
        return string.Join(" | ",found);
    }
}
