using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using Sesway.Core;
using Sesway.Tests;

namespace Sesway.App;

// Temporary Windows CI probe: how does the ActiveX client treat a CertHash
// entry for a loopback test certificate at authentication levels 1 and 2?
internal static class RdpTrustProbe
{
    private delegate bool Visitor(IntPtr window,IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor visit,IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out int process);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr window,StringBuilder name,int length);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window,int message,IntPtr w,IntPtr l);
    private const string Servers = @"Software\Microsoft\Terminal Server Client\Servers\";

    private static async Task<bool> Dialog(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            IntPtr dialog = IntPtr.Zero;
            EnumWindows((handle,_) =>
            {
                GetWindowThreadProcessId(handle,out var process);
                var name = new StringBuilder(64);
                GetClassName(handle,name,name.Capacity);
                if (process != Environment.ProcessId || !IsWindowVisible(handle) || name.ToString()!="#32770") return true;
                dialog = handle;
                return false;
            },IntPtr.Zero);
            if (dialog != IntPtr.Zero)
            {
                PostMessage(dialog,0x10,IntPtr.Zero,IntPtr.Zero);
                return true;
            }
            try { await Task.Delay(100,token); } catch (OperationCanceledException) { }
        }
        return false;
    }

    private static async Task<string> Attempt(EmbeddedRdp rdp,bool strict,string[] keys,byte[] sha1)
    {
        using var fixture = new RdpListener();
        foreach (var key in keys.Select(k => k.Replace("{port}",fixture.Port.ToString())))
        {
            using var entry = Registry.CurrentUser.CreateSubKey(Servers+key);
            entry.SetValue("CertHash",sha1.Length == 0 ? FixtureHash(fixture) : sha1,RegistryValueKind.Binary);
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var token = timeout.Token;
        var profile = new Profile("probe","127.0.0.1","fixture",fixture.Port,Rdp:new Rdp());
        var credential = strict ? RdpCredential.Stored("probe-"+Guid.NewGuid()) : RdpCredential.Entered("probe-"+Guid.NewGuid(),false,true);
        var dialog = Dialog(token);
        var connect = rdp.Run("probe",profile,credential,() => {},token,() => Task.CompletedTask);
        string tls = "no-tls", data = "-";
        try
        {
            using var stream = await fixture.Accept(1,token);
            tls = "tls";
            var first = new byte[1];
            using var read = CancellationTokenSource.CreateLinkedTokenSource(token);
            read.CancelAfter(TimeSpan.FromSeconds(6));
            data = await stream.ReadAsync(first,read.Token) == 1 ? "data 0x"+first[0].ToString("x2") : "closed";
        }
        catch (Exception e) { data = e.GetType().Name; }
        string result;
        try { await connect; result = "completed"; }
        catch (RdpFailure f) { result = $"failure {f.Reason}/{f.Extended} timeout={f.Timeout}"; }
        catch (Exception e) { result = e.GetType().Name; }
        timeout.Cancel();
        var shown = await dialog;
        foreach (var key in keys.Select(k => k.Replace("{port}",fixture.Port.ToString())))
            Registry.CurrentUser.DeleteSubKeyTree(Servers+key,false);
        return $"{tls} {data} dialog={shown} {result}";
    }

    private static byte[] FixtureHash(RdpListener fixture) => Convert.FromHexString(fixture.Sha1);

    public static async Task Run(EmbeddedRdp rdp,string report)
    {
        var lines = new List<string>();
        async Task Case(string name,bool strict,params string[] keys)
        {
            var wrong = name.Contains("wrong");
            string outcome;
            try { outcome = await Attempt(rdp,strict,keys,wrong ? RandomNumberGenerator.GetBytes(20) : []); }
            catch (Exception e) { outcome = "probe error " + e.GetType().Name + " " + e.Message; }
            lines.Add(name + ": " + outcome);
            File.WriteAllLines(Path.Combine(report,"rdp-trust.txt"),lines);
        }
        await Case("L2 none",false);
        await Case("L2 host",false,"127.0.0.1");
        await Case("L2 host:port",false,"127.0.0.1:{port}");
        await Case("L1 none",true);
        await Case("L1 host",true,"127.0.0.1");
        await Case("L1 host:port",true,"127.0.0.1:{port}");
        await Case("L1 wrong host",true,"127.0.0.1");
        await Case("L1 wrong host:port",true,"127.0.0.1:{port}");
        await Case("L2 wrong host",false,"127.0.0.1");
    }
}
