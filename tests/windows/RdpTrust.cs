using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Sesway.Core;
using Sesway.Tests;

namespace Sesway.App;

// Windows smoke build only, loopback fixture only. The Windows client honours a recorded
// certificate (CertHash, SHA-256 under the host name) only at AuthenticationLevel 2.
// A guarded connection must pass silently with the confirmed certificate and refuse any
// other one itself, without ever leaving the Windows warning on screen.
internal static class RdpTrust
{
    private delegate bool Visitor(IntPtr window,IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor visit,IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr window,Visitor visit,IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out int process);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr window,StringBuilder name,int length);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr window,StringBuilder text,int length);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window,int message,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window,int message,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr window);
    private const string Client = @"Software\Microsoft\Terminal Server Client";

    private static string Class(IntPtr window)
    {
        var name = new StringBuilder(64);
        GetClassName(window,name,name.Capacity);
        return name.ToString();
    }

    // accept: tick "Don't ask me again" and press Yes. Otherwise close the dialog.
    private static async Task<string> Dialog(bool accept,CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            IntPtr dialog = IntPtr.Zero;
            EnumWindows((handle,_) =>
            {
                GetWindowThreadProcessId(handle,out var process);
                if (process != Environment.ProcessId || !IsWindowVisible(handle) || Class(handle)!="#32770") return true;
                dialog = handle;
                return false;
            },IntPtr.Zero);
            if (dialog != IntPtr.Zero)
            {
                var buttons = new List<(IntPtr Handle,string Text)>();
                EnumChildWindows(dialog,(handle,_) =>
                {
                    if (Class(handle)=="Button")
                    {
                        var text = new StringBuilder(180);
                        GetWindowText(handle,text,text.Capacity);
                        buttons.Add((handle,text.ToString().Replace("&","").Trim()));
                    }
                    return true;
                },IntPtr.Zero);
                var labels = string.Join("|",buttons.Select(b => b.Text));
                var again = buttons.FirstOrDefault(b => b.Text.StartsWith("Don't ask",StringComparison.OrdinalIgnoreCase));
                var yes = buttons.FirstOrDefault(b => b.Text == "Yes");
                if (accept && again.Handle != IntPtr.Zero && yes.Handle != IntPtr.Zero)
                {
                    SendMessage(again.Handle,0xF1,1,IntPtr.Zero); // BM_SETCHECK
                    PostMessage(dialog,0x111,GetDlgCtrlID(again.Handle),again.Handle); // WM_COMMAND, BN_CLICKED
                    await Task.Delay(300,CancellationToken.None);
                    PostMessage(dialog,0x111,GetDlgCtrlID(yes.Handle),yes.Handle);
                    return "accepted [" + labels + "]";
                }
                PostMessage(dialog,0x10,IntPtr.Zero,IntPtr.Zero);
                return "closed [" + labels + "]";
            }
            try { await Task.Delay(100,token); } catch (OperationCanceledException) { }
        }
        return "none";
    }

    private static async Task<string> Attempt(EmbeddedRdp rdp,RdpListener fixture,bool strict,bool accept,List<string> keys,bool guarded = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var token = timeout.Token;
        var profile = new Profile("probe","127.0.0.1","fixture",fixture.Port,Rdp:new Rdp());
        var credential = guarded ? RdpCredential.Stored("probe-"+Guid.NewGuid(),true)
            : strict ? RdpCredential.Stored("probe-"+Guid.NewGuid()) : RdpCredential.Entered("probe-"+Guid.NewGuid(),false,true);
        // A guarded connection must dismiss the warning itself; the watcher only steps in after 4 s.
        var dialog = guarded ? Task.Delay(4000,CancellationToken.None).ContinueWith(_ => Dialog(false,token)).Unwrap() : Dialog(accept,token);
        var connect = rdp.Run("probe",profile,credential,() => {},token,() => Task.CompletedTask);
        string data;
        try
        {
            using var stream = await fixture.Accept(1,token);
            var first = new byte[1];
            using var read = CancellationTokenSource.CreateLinkedTokenSource(token);
            read.CancelAfter(TimeSpan.FromSeconds(7));
            data = await stream.ReadAsync(first,read.Token) == 1 ? "data" : "closed";
        }
        catch (Exception e) { data = e.GetType().Name; }
        string result;
        try { await connect; result = "completed"; }
        catch (RdpFailure f) { result = $"failure {f.Reason}/{f.Extended} certificate={f.Certificate}"; }
        catch (Exception e) { result = e.GetType().Name; }
        timeout.Cancel();
        return $"{data} dialog={await dialog} {result}";
    }

    public static async Task Run(EmbeddedRdp rdp,string report)
    {
        var lines = new List<string>();
        void Save() => File.WriteAllLines(Path.Combine(report,"rdp-trust.txt"),lines);
        using var original = new RdpListener();
        lines.Add($"fixture sha256={original.Digest}");
        async Task Case(string name,bool strict,byte[]? hash,bool guarded = false)
        {
            using var fixture = new RdpListener(original);
            using (var entry = Registry.CurrentUser.CreateSubKey(Client+@"\Servers\127.0.0.1"))
            {
                if (hash == null) entry.DeleteValue("CertHash",false);
                else entry.SetValue("CertHash",hash,RegistryValueKind.Binary);
            }
            var keys = new List<string>();
            string outcome;
            try { outcome = await Attempt(rdp,fixture,strict,false,keys,guarded); }
            catch (Exception e) { outcome = "probe error " + e.GetType().Name + " " + e.Message; }
            lines.Add(name + ": " + outcome);
            Save();
        }
        var right = Convert.FromHexString(original.Digest);
        var wrong = right.ToArray();
        wrong[0] ^= 0xff;
        await Case("guarded sha256",false,right,true);
        await Case("guarded wrong",false,wrong,true);
        await Case("guarded none",false,null,true);
        Registry.CurrentUser.DeleteSubKeyTree(Client+@"\Servers\127.0.0.1",false);
        Save();
        if (!lines[1].StartsWith("guarded sha256: data dialog=none") && !lines[1].StartsWith("guarded sha256: IOException dialog=none")
            || lines[1].Contains("failure") || !lines.Skip(2).All(l => l.Contains("dialog=none") && l.Contains("certificate=True")))
            throw new InvalidOperationException("Guarded RDP certificate check: " + string.Join(" / ",lines.Skip(1)));
    }
}
