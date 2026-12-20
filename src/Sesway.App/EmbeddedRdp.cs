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
    // Reported sign-in or not, a session still up after this is in use (see Run).
    private static readonly TimeSpan SignInGrace = TimeSpan.FromSeconds(12);
    private readonly Dictionary<string,WindowsFormsHost> hosts = [];
    private readonly Dictionary<string,object> clients = [];
    // Signed-in sessions that follow the tab size ("full" screen mode).
    private readonly Dictionary<string,Func<int,int,bool>> resizers = [];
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
        resizeRetries = 0;
        ScheduleResize(600);
    }

    // Ask the server for a desktop that matches the tab once it stops changing size. A server may
    // refuse until its display channel is up (GNOME Remote Desktop opens it only after handing the
    // session over), so a refused size is asked again a few times.
    private int resizeRetries;
    private void ScheduleResize(int delay)
    {
        resize ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(delay),
            System.Windows.Threading.DispatcherPriority.Background,(_,_) =>
            {
                resize!.Stop();
                if (Locked || !resizers.TryGetValue(visible,out var apply) || bounds.Width < 200 || bounds.Height < 200) return;
                var scale = PresentationSource.FromVisual(root)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
                if (apply((int)Math.Round(bounds.Width*scale),(int)Math.Round(bounds.Height*scale))) resizeRetries = 0;
                else if (++resizeRetries <= 15) ScheduleResize(2000);
            },root.Dispatcher);
        resize.Stop();
        resize.Interval = TimeSpan.FromMilliseconds(delay);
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
    // Stops as soon as Windows itself withdrew the warning (pending turns false).
    private void Dismiss(DateTime until,Func<bool> pending,Action closed)
    {
        if (!pending()) return;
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
        if (found) closed();
        else if (DateTime.UtcNow < until)
            _ = Task.Delay(50).ContinueWith(_ => root.Dispatcher.InvokeAsync(() => Dismiss(until,pending,closed)),TaskScheduler.Default);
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

    // IMsRdpClientNonScriptable: ten password members of IMsTscNonScriptable, then
    // NotifyRedirectDeviceChange and SendKeys. Only the slot count matters for the first ones.
    [ComImport, Guid("2F079C4C-87B2-4AFD-97AB-20CDB43038AE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface INonScriptable
    {
        [PreserveSig] int Slot1(IntPtr a); [PreserveSig] int Slot2(IntPtr a); [PreserveSig] int Slot3(IntPtr a);
        [PreserveSig] int Slot4(IntPtr a); [PreserveSig] int Slot5(IntPtr a); [PreserveSig] int Slot6(IntPtr a);
        [PreserveSig] int Slot7(IntPtr a); [PreserveSig] int Slot8(IntPtr a); [PreserveSig] int Slot9(IntPtr a);
        [PreserveSig] int ResetPassword();
        [PreserveSig] int NotifyRedirectDeviceChange(IntPtr w,IntPtr l);
        [PreserveSig] int SendKeys(int count,[MarshalAs(UnmanagedType.LPArray)] short[] up,[MarshalAs(UnmanagedType.LPArray)] int[] data);
    }

    // IMsRdpClientNonScriptable5, slots in type library order. Only the two credential
    // switches are called: 42 slots come before AllowCredentialSaving, 60 before
    // AllowPromptingForCredentials.
    [ComImport, Guid("4F6996D5-D7B1-412C-B0FF-063718566907"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface INonScriptable5
    {
        [PreserveSig] int A01(); [PreserveSig] int A02(); [PreserveSig] int A03(); [PreserveSig] int A04(); [PreserveSig] int A05(); [PreserveSig] int A06();
        [PreserveSig] int A07(); [PreserveSig] int A08(); [PreserveSig] int A09(); [PreserveSig] int A10(); [PreserveSig] int A11(); [PreserveSig] int A12();
        [PreserveSig] int A13(); [PreserveSig] int A14(); [PreserveSig] int A15(); [PreserveSig] int A16(); [PreserveSig] int A17(); [PreserveSig] int A18();
        [PreserveSig] int A19(); [PreserveSig] int A20(); [PreserveSig] int A21(); [PreserveSig] int A22(); [PreserveSig] int A23(); [PreserveSig] int A24();
        [PreserveSig] int A25(); [PreserveSig] int A26(); [PreserveSig] int A27(); [PreserveSig] int A28(); [PreserveSig] int A29(); [PreserveSig] int A30();
        [PreserveSig] int A31(); [PreserveSig] int A32(); [PreserveSig] int A33(); [PreserveSig] int A34(); [PreserveSig] int A35(); [PreserveSig] int A36();
        [PreserveSig] int A37(); [PreserveSig] int A38(); [PreserveSig] int A39(); [PreserveSig] int A40(); [PreserveSig] int A41(); [PreserveSig] int A42();
        [PreserveSig] int PutAllowCredentialSaving(short value); [PreserveSig] int GetAllowCredentialSaving(out short value);
        [PreserveSig] int B45(); [PreserveSig] int B46(); [PreserveSig] int B47(); [PreserveSig] int B48(); [PreserveSig] int B49(); [PreserveSig] int B50();
        [PreserveSig] int B51(); [PreserveSig] int B52(); [PreserveSig] int B53(); [PreserveSig] int B54(); [PreserveSig] int B55(); [PreserveSig] int B56();
        [PreserveSig] int B57(); [PreserveSig] int B58(); [PreserveSig] int B59(); [PreserveSig] int B60();
        [PreserveSig] int PutAllowPromptingForCredentials(short value); [PreserveSig] int GetAllowPromptingForCredentials(out short value);
    }

    // IMsRdpPreferredRedirectionInfo: put at slot 3, get at slot 4 (checked in the type library of mstscax.dll).
    [ComImport, Guid("FDD029F9-9574-4DEF-8529-64B521CCCAA4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPreferredRedirection
    {
        [PreserveSig] int PutUseRedirectionServerName(short value);
        [PreserveSig] int GetUseRedirectionServerName(out short value);
    }

    // "use redirection server name:i:1". GNOME Remote Desktop's remote login hands the session over
    // with a server redirection; without this the Windows client does not offer RDSTLS for it, and
    // the server shows "Continue With Insecure Connection?" on the remote screen.
    private static void PreferRedirectionServerName(object instance)
    {
        if (instance is IPreferredRedirection redirection) redirection.PutUseRedirectionServerName(-1);
    }

    // A rejected password must come back to Sesway as a disconnect (2055), not open the Windows
    // "Your credentials did not work" window outside Sesway, which offers to remember it.
    private static void NoCredentialPrompts(object instance)
    {
        if (instance is not INonScriptable5 settings) return;
        settings.PutAllowPromptingForCredentials(0);
        settings.PutAllowCredentialSaving(0);
    }

    // Scan codes; 0xE0xx marks an extended key. Each combination presses its keys in order
    // and releases them in reverse.
    private static readonly Dictionary<string,int[]> Combinations = new()
    {
        ["ctrlAltDel"] = [0x1D,0x38,0xE053],
        ["win"] = [0xE05B],
        ["altTab"] = [0x38,0x0F],
        ["ctrlShiftEsc"] = [0x1D,0x2A,0x01],
        ["printScreen"] = [0xE037],
    };

    // Keys that Windows keeps for itself (Ctrl+Alt+Del, Win, Alt+Tab) cannot be typed into the
    // embedded session, so they are sent to the server as one atomic sequence.
    public bool SendKeys(string id,string keys)
    {
        if (Locked || !Combinations.TryGetValue(keys,out var codes) || !clients.TryGetValue(id,out var instance)
            || !hosts.TryGetValue(id,out var host)) return false;
        var order = codes.Concat(codes.Reverse()).ToArray();
        var up = order.Select((_,i) => i < codes.Length ? (short)0 : (short)-1).ToArray();
        var data = order.Select(KeyData).ToArray();
        if (host.Child is Forms.Control control && control.IsHandleCreated) control.Focus();
        return ((INonScriptable)instance).SendKeys(order.Length,up,data) == 0;
    }

    // The control takes the bare scan code, with 0x100 for an extended key, not the lParam
    // layout its documentation describes (checked against xrdp: 0x148 arrives as Up, 0x48 as
    // keypad 8, 0x15B as left Win, while 0xE05B and the lParam extended bit are dropped).
    private static int KeyData(int code) => (code & 0xFF) | ((code & 0xE000) == 0xE000 ? 0x100 : 0);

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
        bool online = false;
        object? instance = null;
        Action onLogin = () => login.TrySetResult();
        Action<int> disconnected = reason => end.TrySetResult(reason);
        Action<int> fatal = code => end.TrySetResult(-Math.Abs(code));
        // Guarded: Windows wants to ask about a certificate that is not the one Sesway confirmed.
        // Answer it with "No" before anyone can accept it. CredSSP delegates nothing until then.
        // With the recorded certificate Windows raises the warning event too, but withdraws it
        // at once (OnAuthenticationWarningDismissed) and shows nothing (seen with xrdp and
        // a FreeRDP server), so only a warning that is still pending counts.
        bool refused = false, warning = false;
        Action onWarning = () =>
        {
            warning = true;
            if (!credential.Guarded)
            {
                // Windows asks the operator itself. The dialog is centred on the session window,
                // which may be parked outside the screen while signing in, so bring it into view.
                _ = root.Dispatcher.InvokeAsync(() => { if (warning) Surface(DateTime.UtcNow.AddSeconds(5)); },
                    System.Windows.Threading.DispatcherPriority.Send);
                return;
            }
            _ = root.Dispatcher.InvokeAsync(() => Dismiss(DateTime.UtcNow.AddSeconds(5),() => warning && !refused,() => refused = true),
                System.Windows.Threading.DispatcherPriority.Send);
        };
        Action onWarningGone = () => warning = false;
        Panel.SetZIndex(host,10);
        hosts.Add(id,host);
        try
        {
            root.Children.Add(host);
            root.UpdateLayout();
            client.CreateControl();
            instance = client.Instance;
            clients[id] = instance;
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
            ComEventsHelper.Combine(instance,Events,19,onWarningGone);
            NoCredentialPrompts(instance);
            PreferRedirectionServerName(instance);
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
                // Windows reports the sign-in (Save Session Info). xrdp and GNOME Remote Desktop never
                // do: their session, or their own sign-in screen, is simply on screen. A session that
                // stays up this long is in use, so it counts as connected without that report.
                await Task.WhenAny(login.Task,end.Task,Task.Delay(SignInGrace,token)).WaitAsync(token);
            }
            if (!end.Task.IsCompleted && (login.Task.IsCompletedSuccessfully || transportReady.Task.IsCompleted))
            {
                online = true;
                connected();
                if (settings.Screen != "window")
                {
                    int lastWidth = settings.Width, lastHeight = settings.Height;
                    resizers[id] = (width,height) =>
                    {
                        width = Math.Min(width,8192) & ~1;
                        height = Math.Min(height,8192);
                        if (width == lastWidth && height == lastHeight) return true;
                        try
                        {
                            rdp.UpdateSessionDisplaySettings((uint)width,(uint)height,(uint)width,(uint)height,0u,100u,100u);
                            (lastWidth,lastHeight) = (width,height);
                            return true;
                        }
                        catch (Exception)
                        {
                            return false; /* Older servers keep the first size; smart sizing scales it. */
                        }
                    };
                    // The tab may already differ from the size the session started with.
                    if (visible == id) { resizeRetries = 0; ScheduleResize(300); }
                }
                Refresh();
                // Only a reported sign-in proves the password; a session without one may be
                // sitting on the server's own sign-in screen.
                if (await Task.WhenAny(login.Task,end.Task).WaitAsync(token) == login.Task && !end.Task.IsCompleted)
                    await loggedIn();
            }
            int reason = await end.Task.WaitAsync(token);
            if (refused) throw new RdpFailure(reason,0,"",certificate:true);
            if (online && reason is 0 or 1 or 2 or 3) return;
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
                    ComEventsHelper.Remove(instance,Events,19,onWarningGone);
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
            clients.Remove(id);
            resizers.Remove(id);
            root.Children.Remove(host);
            if (hosts.Count == 0 || visible == id) Clip(null);
        }
    }
}
