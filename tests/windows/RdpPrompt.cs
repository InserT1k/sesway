using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Sesway.Core;
using Sesway.Tests;

namespace Sesway.App;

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
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr window,StringBuilder text,int length);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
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
            // mstscax uses custom control IDs, not the MessageBox IDYES/IDNO
            // constants. Check the enabled captions in the English CI image.
            var buttons = new List<string>();
            EnumChildWindows(dialog,(handle,_) =>
            {
                if (Class(handle)=="Button" && IsWindowVisible(handle) && IsWindowEnabled(handle))
                {
                    var text = new StringBuilder(180);
                    GetWindowText(handle,text,text.Capacity);
                    buttons.Add(text.ToString().Replace("&","").Trim());
                }
                return true;
            },IntPtr.Zero);
            PostMessage(dialog,0x10,IntPtr.Zero,IntPtr.Zero); // WM_CLOSE
            var labels = string.Join(" | ",buttons);
            File.WriteAllText(Path.Combine(report,"rdp-prompt.txt"),"ActiveX loopback dialog buttons: "+labels);
            // English CI image or a Ukrainian Windows client.
            if (!(buttons.Contains("Yes") && buttons.Contains("No") || buttons.Contains("Так") && buttons.Contains("Ні")) ||
                !buttons.Any(b => b.Contains("certificate",StringComparison.OrdinalIgnoreCase) || b.Contains("сертифіка",StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Expected RDP certificate warning with Yes/No. Buttons "+labels);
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
