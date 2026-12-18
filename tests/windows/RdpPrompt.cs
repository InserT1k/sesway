using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using HostDesk.Core;
using HostDesk.Tests;

namespace HostDesk.App;

// Windows smoke build only. Observe the actual ActiveX warning on an isolated
// TLS listener. Never click Yes, submit credentials or modify the trust store.
internal static class RdpPrompt
{
    private delegate bool Visitor(IntPtr window,IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor visit,IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr window,Visitor visit,IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out int process);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr window,StringBuilder name,int length);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr window);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window,int message,IntPtr w,IntPtr l);

    private static string Class(IntPtr window)
    {
        var value = new StringBuilder(128);
        GetClassName(window,value,value.Capacity);
        return value.ToString();
    }

    private static async Task Watch(string report,CancellationToken token)
    {
        while (true)
        {
            await Task.Delay(150,token).ConfigureAwait(false);
            IntPtr dialog = IntPtr.Zero;
            EnumWindows((handle,_) =>
            {
                GetWindowThreadProcessId(handle,out var process);
                if (process != Environment.ProcessId || !IsWindowVisible(handle) || Class(handle)!="#32770") return true;
                dialog = handle;
                return false;
            },IntPtr.Zero);
            if (dialog == IntPtr.Zero) continue;
            var buttons = new List<int>();
            EnumChildWindows(dialog,(handle,_) =>
            {
                if (Class(handle)=="Button" && IsWindowVisible(handle)) buttons.Add(GetDlgCtrlID(handle));
                return true;
            },IntPtr.Zero);
            PostMessage(dialog,0x10,IntPtr.Zero,IntPtr.Zero); // WM_CLOSE
            var ids = string.Join(",",buttons);
            File.WriteAllText(Path.Combine(report,"rdp-prompt.txt"),"Windows dialog button IDs: "+ids);
            if (!buttons.Contains(6) || !buttons.Contains(7)) throw new InvalidOperationException("Expected RDP Yes/No. Buttons "+ids);
            return;
        }
    }

    public static async Task Verify(EmbeddedRdp rdp,string report)
    {
        using var fixture = new RdpListener();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        var profile = new Profile("test","127.0.0.1","fixture",fixture.Port,Rdp:new Rdp());
        var accept = fixture.Accept(1,token);
        var watch = Task.Run(() => Watch(report,token),token);
        var connect = rdp.Run("cert",profile,RdpCredential.Entered("",false,true),
            () => throw new InvalidOperationException("Unexpected desktop"),token,() => Task.CompletedTask);
        try
        {
            if (await Task.WhenAny(accept,connect,watch)==connect) await connect;
            using var tls = await accept;
            await watch;
            try { await connect; throw new InvalidOperationException("Warning was not cancelled."); }
            catch (RdpFailure failure) when (!failure.Timeout) { }
        }
        finally { timeout.Cancel(); }
    }
}
