using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using HostDesk.Core;
using Forms = System.Windows.Forms;

namespace HostDesk.App;

// The system Remote Desktop ActiveX control runs on the same STA as the WPF window.
// Each session owns a child HWND. WebView reports the visible part of its tab in DIPs.
internal sealed class EmbeddedRdp(Grid root)
{
    private sealed class Client(string clsid) : Forms.AxHost(clsid)
    {
        public object Instance => GetOcx() ?? throw new InvalidOperationException();
    }

    private static readonly Guid Events = new("336d5562-efa8-482e-8cb3-c5c0fc7a7db6");
    private readonly Dictionary<string,WindowsFormsHost> hosts = [];
    private string visible = "";
    private Rect bounds;
    public bool Locked { get; set; }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int cx,int cy,uint flags);

    public void Position(string id,int x,int y,int width,int height)
    {
        visible = id;
        bounds = new(x,y,width,height);
        Refresh();
    }

    public void Refresh()
    {
        foreach (var (id,host) in hosts)
        {
            if (Locked || visible != id || bounds.Width < 100 || bounds.Height < 80)
            {
                host.Visibility = Visibility.Hidden;
                continue;
            }
            host.Margin = new Thickness(bounds.X,bounds.Y,0,0);
            host.Width = bounds.Width;
            host.Height = bounds.Height;
            host.Visibility = Visibility.Visible;
            if (host.Handle != IntPtr.Zero) SetWindowPos(host.Handle,IntPtr.Zero,0,0,0,0,0x13);
        }
    }

    public async Task Run(string id,Profile p,string password,Action connected,CancellationToken token,Func<Task> loggedIn,
        bool testOnly = false)
    {
        var settings = p.Rdp!;
        var type = Type.GetTypeFromProgID("MsRdpClient10NotSafeForScripting")
            ?? Type.GetTypeFromProgID("MsRdpClient9NotSafeForScripting")
            ?? Type.GetTypeFromCLSID(new Guid("A0C63C30-F08D-4AB4-907C-34905D770C7D"))
            ?? throw new FileNotFoundException(null,"mstsc.exe");
        using var client = new Client(type.GUID.ToString());
        using var host = new WindowsFormsHost
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Width = 640, Height = 480, Child = client
        };
        var end = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var login = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        object? instance = null;
        Action onLogin = () => login.TrySetResult();
        Action<int> disconnected = reason => end.TrySetResult(reason);
        hosts.Add(id,host);
        try
        {
            root.Children.Add(host);
            root.UpdateLayout();
            client.CreateControl();
            instance = client.Instance;
            Refresh();
            dynamic rdp = instance;
            rdp.Server = p.Host;
            rdp.UserName = p.User;
            if (settings.Domain.Length > 0) rdp.Domain = settings.Domain;
            rdp.DesktopWidth = settings.Width;
            rdp.DesktopHeight = settings.Height;
            rdp.ColorDepth = 32;
            dynamic advanced = rdp.AdvancedSettings8;
            advanced.RDPPort = p.Port;
            advanced.EnableCredSspSupport = true;
            advanced.AuthenticationLevel = (uint)2;
            advanced.SmartSizing = true;
            advanced.RedirectClipboard = settings.Clipboard;
            advanced.RedirectDrives = settings.Drives;
            advanced.ConnectToAdministerServer = settings.Admin;
            advanced.ClearTextPassword = password;
            if (settings.Gateway != "")
            {
                dynamic transport = rdp.TransportSettings2;
                transport.GatewayHostname = settings.Gateway;
                transport.GatewayUsageMethod = (uint)1;
                transport.GatewayProfileUsageMethod = (uint)1;
            }
            ComEventsHelper.Combine(instance,Events,3,onLogin);
            ComEventsHelper.Combine(instance,Events,4,disconnected);
            if (testOnly) return;
            token.ThrowIfCancellationRequested();
            rdp.Connect();
            await Task.WhenAny(login.Task,end.Task).WaitAsync(TimeSpan.FromMinutes(3),token);
            if (!login.Task.IsCompleted) throw new IOException("rdpFailed");
            connected();
            await loggedIn();
            await end.Task.WaitAsync(token);
        }
        catch (Exception e) when (!testOnly && e is not OperationCanceledException and not TimeoutException)
        {
            throw new IOException("rdpFailed");
        }
        finally
        {
            if (instance != null)
            {
                try
                {
                    ComEventsHelper.Remove(instance,Events,3,onLogin);
                    ComEventsHelper.Remove(instance,Events,4,disconnected);
                    dynamic control = instance;
                    if (control.Connected != 0) control.Disconnect();
                }
                catch (Exception) { /* The native client may have already disconnected. */ }
            }
            hosts.Remove(id);
            root.Children.Remove(host);
        }
    }
}
