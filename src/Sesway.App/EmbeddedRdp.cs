using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using Sesway.Core;
using Forms = System.Windows.Forms;

namespace Sesway.App;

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
    // Signed-in sessions that follow the tab size ("full" screen mode).
    private readonly Dictionary<string,Action<int,int>> resizers = [];
    private System.Windows.Threading.DispatcherTimer? resize;
    private string visible = "";
    private Rect bounds;
    // Menus and dialogs of the page that lie over the remote screen, in the same units as bounds.
    private Rect[] holes = [];
    public bool Locked { get; set; }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int cx,int cy,uint flags);

    public void Position(string id,int x,int y,int width,int height,IReadOnlyList<Rect>? over = null)
    {
        visible = id;
        bounds = new(x,y,width,height);
        holes = over?.Take(8).ToArray() ?? [];
        Refresh();
        if (!resizers.ContainsKey(id) || width < 200 || height < 200) return;
        // Ask the server for a matching desktop once the tab stops changing size.
        resize ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(600),
            System.Windows.Threading.DispatcherPriority.Background,(_,_) =>
            {
                resize!.Stop();
                if (Locked || !resizers.TryGetValue(visible,out var apply) || bounds.Width < 200 || bounds.Height < 200) return;
                var scale = PresentationSource.FromVisual(root)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
                apply((int)Math.Round(bounds.Width*scale),(int)Math.Round(bounds.Height*scale));
            },root.Dispatcher);
        resize.Stop();
        resize.Start();
    }

    private static void Raise(WindowsFormsHost host)
    {
        if (host.IsVisible && host.Handle != IntPtr.Zero)
            SetWindowPos(host.Handle,IntPtr.Zero,0,0,0,0,0x13);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetFocus();
    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent,IntPtr window);

    private delegate bool Visitor(IntPtr window,IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor visit,IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out int process);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr window,System.Text.StringBuilder name,int length);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window,int message,IntPtr w,IntPtr l);

    private const string DialogClass = "#" + "32770"; // standard Windows dialog window class

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);

    // Move a Windows dialog of this process that opened outside every monitor to the middle of Sesway.
    private void Surface(DateTime until)
    {
        bool found = false;
        var owner = Window.GetWindow(root);
        var main = owner == null ? IntPtr.Zero : new System.Windows.Interop.WindowInteropHelper(owner).Handle;
        EnumWindows((handle,_) =>
        {
            GetWindowThreadProcessId(handle,out var process);
            var name = new System.Text.StringBuilder(16);
            if (process == Environment.ProcessId && IsWindowVisible(handle) && GetClassName(handle,name,name.Capacity) > 0
                && name.ToString() == DialogClass)
            {
                found = true;
                if (MonitorFromWindow(handle,0) == IntPtr.Zero && main != IntPtr.Zero
                    && GetWindowRect(handle,out var box) && GetWindowRect(main,out var frame))
                {
                    int width = box.Right - box.Left, height = box.Bottom - box.Top;
                    SetWindowPos(handle,IntPtr.Zero,frame.Left + (frame.Right - frame.Left - width) / 2,
                        frame.Top + (frame.Bottom - frame.Top - height) / 2,0,0,0x15); // NOSIZE | NOZORDER | NOACTIVATE
                }
                SetForegroundWindow(handle);
            }
            return true;
        },IntPtr.Zero);
        if (!found && DateTime.UtcNow < until)
            _ = Task.Delay(50).ContinueWith(_ => root.Dispatcher.InvokeAsync(() => Surface(until)),TaskScheduler.Default);
    }

    // Close the Windows certificate warning of this process (WM_CLOSE answers "No").
    // The dialog is modal, so this runs again from its message loop until it is gone.
    private void Dismiss(DateTime until)
    {
        bool found = false;
        EnumWindows((handle,_) =>
        {
            GetWindowThreadProcessId(handle,out var process);
            var name = new System.Text.StringBuilder(16);
            if (process == Environment.ProcessId && IsWindowVisible(handle) && GetClassName(handle,name,name.Capacity) > 0
                && name.ToString() == DialogClass)
            {
                PostMessage(handle,0x10,IntPtr.Zero,IntPtr.Zero);
                found = true;
            }
            return true;
        },IntPtr.Zero);
        if (!found && DateTime.UtcNow < until)
            _ = Task.Delay(50).ContinueWith(_ => root.Dispatcher.InvokeAsync(() => Dismiss(until)),TaskScheduler.Default);
    }

    // Far outside any monitor. The window stays visible to the ActiveX control.
    private static readonly Thickness Parked = new(-30000,-30000,0,0);

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window,out Bounds rect);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr window,IntPtr region,bool redraw);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left,int top,int right,int bottom);
    [DllImport("gdi32.dll")] private static extern int CombineRgn(IntPtr target,IntPtr first,IntPtr second,int mode);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr value);
    [StructLayout(LayoutKind.Sequential)] private struct Bounds { public int Left, Top, Right, Bottom; }
    private string clipped = "";
    private string covered = "";

    // WebView2 composes its page with DirectComposition, which DWM draws above sibling child
    // windows whatever their z-order. Cut the visible RDP rectangle out of the WebView2
    // window so the remote screen (a logon banner, for example) can be seen and clicked.
    private void Clip(WindowsFormsHost? host)
    {
        if (root.Children.Count == 0 || root.Children[0] is not System.Windows.Interop.HwndHost web || web.Handle == IntPtr.Zero) return;
        if (host == null || host.Handle == IntPtr.Zero || !GetWindowRect(host.Handle,out var hole) || !GetWindowRect(web.Handle,out var page))
        {
            if (clipped.Length != 0) SetWindowRgn(web.Handle,IntPtr.Zero,true);
            clipped = "";
            return;
        }
        int x = hole.Left - page.Left, y = hole.Top - page.Top, right = hole.Right - page.Left, bottom = hole.Bottom - page.Top;
        // Page menus and dialogs over the remote screen stay on the page: they are cut out of
        // the RDP window and left in the WebView2 window, so the remote screen stays visible
        // around them instead of going blank.
        var scale = PresentationSource.FromVisual(root)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        var over = holes.Select(r => (
                Left: Math.Max(x,(int)Math.Floor(r.X*scale)), Top: Math.Max(y,(int)Math.Floor(r.Y*scale)),
                Right: Math.Min(right,(int)Math.Ceiling(r.Right*scale)), Bottom: Math.Min(bottom,(int)Math.Ceiling(r.Bottom*scale))))
            .Where(r => r.Left < r.Right && r.Top < r.Bottom).ToArray();
        var key = $"{x},{y},{right},{bottom}" + string.Concat(over.Select(r => $";{r.Left},{r.Top},{r.Right},{r.Bottom}"));
        if (key != clipped)
        {
            // A region far larger than any window, so resizing the window never clips the page.
            var region = CreateRectRgn(-32768,-32768,32767,32767);
            var cut = CreateRectRgn(x,y,right,bottom);
            foreach (var r in over) Subtract(cut,r.Left,r.Top,r.Right,r.Bottom);
            CombineRgn(region,region,cut,4); // RGN_DIFF
            DeleteObject(cut);
            if (SetWindowRgn(web.Handle,region,true) == 0) DeleteObject(region);
            else clipped = key;
        }
        // Keyed by window: a parked session keeps its cut until it is shown again.
        var local = host.Handle + string.Concat(over.Select(r => $";{r.Left-x},{r.Top-y},{r.Right-x},{r.Bottom-y}"));
        if (local == covered) return;
        covered = local;
        if (over.Length == 0)
        {
            SetWindowRgn(host.Handle,IntPtr.Zero,true);
            return;
        }
        var screen = CreateRectRgn(0,0,right-x,bottom-y);
        foreach (var r in over) Subtract(screen,r.Left-x,r.Top-y,r.Right-x,r.Bottom-y);
        if (SetWindowRgn(host.Handle,screen,true) == 0)
        {
            DeleteObject(screen);
            covered = "";
        }
    }

    private static void Subtract(IntPtr region,int left,int top,int right,int bottom)
    {
        var part = CreateRectRgn(left,top,right,bottom);
        CombineRgn(region,region,part,4); // RGN_DIFF
        DeleteObject(part);
    }

    public void Refresh()
    {
        WindowsFormsHost? shown = null;
        foreach (var (id,host) in hosts)
        {
            if (Locked || visible != id || bounds.Width < 100 || bounds.Height < 80)
            {
                // Never hide the control itself. An ActiveX that is made invisible while it
                // connects can be deactivated and then paint only an empty surface when it is
                // shown again. Park it outside the window and take keyboard input away instead.
                var focus = GetFocus();
                if (host.Handle != IntPtr.Zero && focus != IntPtr.Zero && (focus == host.Handle || IsChild(host.Handle,focus)))
                    root.Children[0].Focus();
                host.IsEnabled = false;
                host.Margin = Parked;
                continue;
            }
            host.Margin = new Thickness(bounds.X,bounds.Y,0,0);
            host.Width = bounds.Width;
            host.Height = bounds.Height;
            host.IsEnabled = true;
            host.Visibility = Visibility.Visible;
            Raise(host);
            shown = host;
            // WPF and WebView2 may re-order their child windows during layout. The host window
            // only reaches its new place after layout, so cut the page out afterwards.
            _ = host.Dispatcher.InvokeAsync(() =>
            {
                if (!Locked && visible==id && hosts.GetValueOrDefault(id)==host)
                {
                    Raise(host);
                    Clip(host);
                }
            },System.Windows.Threading.DispatcherPriority.Loaded);
        }
        if (shown == null) Clip(null);
    }

    public async Task Run(string id,Profile p,RdpCredential credential, Action connected,CancellationToken token,Func<Task> loggedIn,
        bool testOnly = false,Action<string>? phase = null)
    {
        var settings = p.Rdp!;
        var type = Type.GetTypeFromProgID("MsRdpClient10NotSafeForScripting")
            ?? Type.GetTypeFromProgID("MsRdpClient9NotSafeForScripting")
            ?? Type.GetTypeFromCLSID(new Guid("A0C63C30-F08D-4AB4-907C-34905D770C7D"))
            ?? throw new FileNotFoundException(null,"mstsc.exe");
        using var client = new Client(type.GUID.ToString()) { Dock=Forms.DockStyle.Fill };
        using var host = new WindowsFormsHost
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Width = 640, Height = 480, Child = client
        };
        var end = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var transportReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action onConnected = () => transportReady.TrySetResult();
        var login = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        object? instance = null;
        Action onLogin = () => login.TrySetResult();
        Action<int> disconnected = reason => end.TrySetResult(reason);
        Action<int> fatal = code => end.TrySetResult(-Math.Abs(code));
        // Guarded: Windows wants to ask about a certificate that is not the one Sesway confirmed.
        // Answer it with "No" before anyone can accept it. CredSSP delegates nothing until then.
        bool refused = false;
        Action onWarning = () =>
        {
            if (!credential.Guarded)
            {
                // Windows asks the operator itself. The dialog is centred on the session window,
                // which may be parked outside the screen while signing in, so bring it into view.
                _ = root.Dispatcher.InvokeAsync(() => Surface(DateTime.UtcNow.AddSeconds(5)),System.Windows.Threading.DispatcherPriority.Send);
                return;
            }
            refused = true;
            _ = root.Dispatcher.InvokeAsync(() => Dismiss(DateTime.UtcNow.AddSeconds(5)),System.Windows.Threading.DispatcherPriority.Send);
        };
        Panel.SetZIndex(host,10);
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
            var identity = settings.Identity(p.User);
            rdp.UserName = identity.User;
            if (identity.Domain.Length > 0) rdp.Domain = identity.Domain;
            rdp.DesktopWidth = settings.Width;
            rdp.DesktopHeight = settings.Height;
            rdp.ColorDepth = 32;
            dynamic advanced = rdp.AdvancedSettings8;
            advanced.RDPPort = p.Port;
            advanced.EnableCredSspSupport = credential.CredSsp;
            advanced.AuthenticationLevel = credential.AuthenticationLevel;
            advanced.SmartSizing = true;
            advanced.RedirectClipboard = settings.Clipboard;
            advanced.RedirectDrives = settings.Drives;
            advanced.ConnectToAdministerServer = settings.Admin;
            advanced.EnableAutoReconnect = false;
            advanced.singleConnectionTimeout = 30;
            advanced.overallConnectionTimeout = 45;
            if (settings.Gateway != "")
            {
                dynamic transport = rdp.TransportSettings2;
                transport.GatewayHostname = settings.Gateway;
                transport.GatewayUsageMethod = (uint)1;
                transport.GatewayProfileUsageMethod = (uint)1;
            }
            // Fail closed before supplying a credential, including when the control rejected a setting.
            if ((uint)advanced.AuthenticationLevel != credential.AuthenticationLevel || (bool)advanced.EnableCredSspSupport != credential.CredSsp)
                throw new InvalidOperationException();
            ComEventsHelper.Combine(instance,Events,18,onWarning);
            if (credential.Password.Length != 0) advanced.ClearTextPassword = credential.Password;
            ComEventsHelper.Combine(instance,Events,2,onConnected);
            ComEventsHelper.Combine(instance,Events,10,fatal);
            ComEventsHelper.Combine(instance,Events,3,onLogin);
            ComEventsHelper.Combine(instance,Events,4,disconnected);
            if (testOnly) return;
            token.ThrowIfCancellationRequested();
            phase?.Invoke("rdpOpening");
            rdp.Connect();
            Refresh();
            await Task.WhenAny(transportReady.Task,login.Task,end.Task).WaitAsync(TimeSpan.FromSeconds(50),token);
            if (!end.Task.IsCompleted && !login.Task.IsCompleted)
            {
                phase?.Invoke("rdpSigningIn");
                Refresh();
                await Task.WhenAny(login.Task,end.Task).WaitAsync(TimeSpan.FromSeconds(120),token);
            }
            if (login.Task.IsCompletedSuccessfully && !end.Task.IsCompleted)
            {
                connected();
                if (settings.Screen != "window")
                {
                    int lastWidth = settings.Width, lastHeight = settings.Height;
                    resizers[id] = (width,height) =>
                    {
                        width = Math.Min(width,8192) & ~1;
                        height = Math.Min(height,8192);
                        if (width == lastWidth && height == lastHeight) return;
                        try
                        {
                            rdp.UpdateSessionDisplaySettings((uint)width,(uint)height,(uint)width,(uint)height,0u,100u,100u);
                            (lastWidth,lastHeight) = (width,height);
                        }
                        catch (Exception) { /* Older servers keep the first size; smart sizing scales it. */ }
                    };
                }
                Refresh();
                await loggedIn();
            }
            int reason = await end.Task.WaitAsync(token);
            if (refused) throw new RdpFailure(reason,0,"",certificate:true);
            if (login.Task.IsCompletedSuccessfully && reason is 0 or 1 or 2 or 3) return;
            int extended = 0;
            string description = "";
            try
            {
                extended = (int)rdp.ExtendedDisconnectReason;
                if (reason > 0) description = (string)rdp.GetErrorDescription((uint)reason,(uint)extended) ?? "";
            }
            catch (Exception) { /* Some Windows clients only provide the numeric code. */ }
            throw new RdpFailure(reason,extended,description);
        }
        catch (TimeoutException) { throw new RdpFailure(0,0,"",timeout:!refused,certificate:refused); }
        catch (Exception e) when (!testOnly && e is not OperationCanceledException and not RdpFailure)
        {
            throw new RdpFailure(e.HResult,0,"");
        }
        finally
        {
            if (instance != null)
            {
                try
                {
                    ComEventsHelper.Remove(instance,Events,18,onWarning);
                    ComEventsHelper.Remove(instance,Events,2,onConnected);
                    ComEventsHelper.Remove(instance,Events,10,fatal);
                    ComEventsHelper.Remove(instance,Events,3,onLogin);
                    ComEventsHelper.Remove(instance,Events,4,disconnected);
                    dynamic control = instance;
                    if (control.Connected != 0) control.Disconnect();
                }
                catch (Exception) { /* The native client may have already disconnected. */ }
            }
            hosts.Remove(id);
            resizers.Remove(id);
            root.Children.Remove(host);
            if (hosts.Count == 0 || visible == id) Clip(null);
        }
    }
}
