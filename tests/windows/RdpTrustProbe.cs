using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Sesway.Core;
using Sesway.Tests;

namespace Sesway.App;

// Temporary Windows CI probe on a loopback fixture only. It finds out what the
// ActiveX client records for "Don't ask me again", whether that record silences
// the next warning, and what OnReceivedTSPublicKey delivers.
internal static class RdpTrustProbe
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

    private static Dictionary<string,byte[]> Snapshot()
    {
        var values = new Dictionary<string,byte[]>();
        void Walk(RegistryKey key,string path)
        {
            foreach (var name in key.GetValueNames())
            {
                var value = key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                values[path+"!"+name] = value switch
                {
                    byte[] bytes => bytes,
                    string text => Encoding.UTF8.GetBytes(text),
                    null => [],
                    _ => Encoding.UTF8.GetBytes(value.ToString() ?? "")
                };
            }
            foreach (var child in key.GetSubKeyNames())
            {
                using var sub = key.OpenSubKey(child);
                if (sub != null) Walk(sub,path+"\\"+child);
            }
        }
        using var root = Registry.CurrentUser.OpenSubKey(Client);
        if (root != null) Walk(root,"");
        return values;
    }

    private delegate void PublicKey(string key,ref bool go);

    private static async Task<string> Attempt(EmbeddedRdp rdp,RdpListener fixture,bool strict,bool accept,List<string> keys)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var token = timeout.Token;
        var profile = new Profile("probe","127.0.0.1","fixture",fixture.Port,Rdp:new Rdp());
        var credential = strict ? RdpCredential.Stored("probe-"+Guid.NewGuid()) : RdpCredential.Entered("probe-"+Guid.NewGuid(),false,true);
        var dialog = Dialog(accept,token);
        EmbeddedRdp.Probe = instance =>
        {
            try
            {
                dynamic control = instance;
                control.AdvancedSettings8.NotifyTSPublicKey = true;
                ComEventsHelper.Combine(instance,new Guid("336d5562-efa8-482e-8cb3-c5c0fc7a7db6"),16,new PublicKey((string key,ref bool go) =>
                {
                    var bytes = MemoryMarshal.AsBytes(key.AsSpan()).ToArray();
                    var cert = fixture.Certificate;
                    string Match(byte[] candidate) => bytes.AsSpan().SequenceEqual(candidate) ? "equal" :
                        bytes.Length > 0 && candidate.AsSpan().IndexOf(bytes) >= 0 ? "inside" :
                        bytes.AsSpan().IndexOf(candidate) >= 0 ? "contains" : "no";
                    keys.Add($"key chars={key.Length} bytes={bytes.Length} head={Convert.ToHexString(bytes.AsSpan(0,Math.Min(12,bytes.Length)))} " +
                        $"pkcs1={Match(cert.GetPublicKey())} spki={Match(cert.PublicKey.ExportSubjectPublicKeyInfo())} cert={Match(cert.RawData)} go-in={go}");
                    go = true;
                }));
            }
            catch (Exception e) { keys.Add("notify error " + e.GetType().Name + " " + e.Message); }
        };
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
        catch (RdpFailure f) { result = $"failure {f.Reason}/{f.Extended}"; }
        catch (Exception e) { result = e.GetType().Name; }
        EmbeddedRdp.Probe = null;
        timeout.Cancel();
        return $"{data} dialog={await dialog} {result}";
    }

    public static async Task Run(EmbeddedRdp rdp,string report)
    {
        var lines = new List<string>();
        void Save() => File.WriteAllLines(Path.Combine(report,"rdp-trust.txt"),lines);
        using var fixture = new RdpListener();
        lines.Add($"fixture sha1={fixture.Sha1} port={fixture.Port}");
        var before = Snapshot();
        async Task Case(string name,bool strict,bool accept)
        {
            var keys = new List<string>();
            string outcome;
            try { outcome = await Attempt(rdp,fixture,strict,accept,keys); }
            catch (Exception e) { outcome = "probe error " + e.GetType().Name + " " + e.Message; }
            lines.Add(name + ": " + outcome);
            lines.AddRange(keys.Select(k => "  " + k));
            Save();
        }
        await Case("L2 accept+remember",false,true);
        var after = Snapshot();
        foreach (var (path,value) in after)
            if (!before.TryGetValue(path,out var old) || !old.AsSpan().SequenceEqual(value))
                lines.Add($"  registry {path} = {(value.Length <= 64 ? Convert.ToHexString(value) : value.Length + " bytes")}" +
                    (Convert.ToHexString(value) == fixture.Sha1 ? " (fixture SHA-1)" : ""));
        Save();
        await Case("L2 again",false,false);
        await Case("L1 again",true,false);
        foreach (var path in after.Keys.Except(before.Keys).Select(p => p.Split('!')[0]).Distinct())
            if (path.Length > 0) Registry.CurrentUser.DeleteSubKeyTree(Client+path,false);
        Save();
    }
}
