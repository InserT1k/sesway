using System.IO;
using System.Security.Cryptography;
using System.Windows.Controls;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;
using Sesway.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Color = System.Drawing.Color;

namespace Sesway.App;

public partial class App : Application
{
    private const string Address = "https://sesway.invalid/index.html";
#if WINDOWS_SMOKE
    private static readonly string Local = Path.Combine(Path.GetTempPath(), "Sesway-Test-" + Guid.NewGuid());
    private readonly Store store = EncryptedStore(Local);
#else
    private static readonly string Local = AppFolders.Local;
    private readonly Store store = EncryptedStore(AppFolders.Roaming);
#endif
    private static readonly string? installerLanguage = InstallerLanguage.Read();
    private static Store EncryptedStore(string path) => new(path,
        bytes => ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser),
        bytes => ProtectedData.Unprotect(bytes,null,DataProtectionScope.CurrentUser),
        InterfaceLanguage.Initial(installerLanguage, System.Globalization.CultureInfo.CurrentUICulture));
    private readonly string assets = Path.Combine(AppContext.BaseDirectory, "web");
    private FileStream? instance;
    private Dictionary<string,string> messages = [];
    private WebView2 view = null!;
    private Controller controller = null!;
    private bool exiting;
    private bool confirmingExit;
    private JsonElement palette;
    private Dictionary<string,string> uk = [], en = [];
    private string Text(string key) => (store.Current.Language == "en" ? en : uk)[key];
    private EmbeddedRdp rdp = null!;
    private AppLock appLock = null!;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
#if WINDOWS_SMOKE
        if (Environment.GetEnvironmentVariable("SESWAY_SMOKE_SIGNED") is { } signedPackage)
        {
            await TestSignedUpdate(signedPackage);
            return;
        }
#endif
        try
        {
            await Task.Run(VerifyInterface);
            uk = await Read<Dictionary<string,string>>("uk.json");
            en = await Read<Dictionary<string,string>>("en.json");
            messages = store.Current.Language == "en" ? en : uk;
            palette = await Read<JsonElement>("tokens.json");
            Directory.CreateDirectory(Local);
            try { instance = File.Open(Path.Combine(Local, "instance"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { Stop("running"); return; }
            await Task.Run(() => store.Load(() => Dispatcher.Invoke(() =>
                new AppDialog(null,palette.GetProperty("dark"),Text("recoverTitle"),Text("recover"),
                    Text("recoverAction"),Text("cancel")).ShowDialog() == true)));
            if (InterfaceLanguage.FromInstaller(installerLanguage, InstallerLanguage.LastApplied(Local)) is { } chosen
                && chosen != store.Current.Language)
                store.Update(w => w with { Language = chosen });
            InstallerLanguage.Remember(Local, installerLanguage);
            messages = store.Current.Language == "en" ? en : uk;
            // Do not inherit debug pipes, browser flags or a different browser/profile directory.
            foreach (var key in new[] { "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS","WEBVIEW2_PIPE_FOR_SCRIPT_DEBUGGER",
                "WEBVIEW2_WAIT_FOR_SCRIPT_DEBUGGER","WEBVIEW2_BROWSER_EXECUTABLE_FOLDER","WEBVIEW2_USER_DATA_FOLDER" })
                Environment.SetEnvironmentVariable(key,null);
            var runtime = await Task.Run(() => BundledBrowser.Prepare(AppContext.BaseDirectory));
            CoreWebView2Environment.GetAvailableBrowserVersionString(runtime);
            var background = palette.GetProperty(store.Current.Theme).GetProperty("surface.1").GetString()!;
            var color = Color.FromArgb(Convert.ToInt32(background[1..], 16) | unchecked((int)0xff000000));
            view = new WebView2 { DefaultBackgroundColor = color, AllowExternalDrop = true };
            var root = new Grid { Children = { view } };
            rdp = new EmbeddedRdp(root);
            var passwords = new PasswordSafe(Local,
                bytes => ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser),
                bytes => ProtectedData.Unprotect(bytes,null,DataProtectionScope.CurrentUser));
            appLock = new AppLock(root,view,rdp,passwords,store,Text,palette);
            MainWindow = new Window
            {
                Title = "Sesway", Width = 1280, Height = 800, MinWidth = 390, MinHeight = 480,
                WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = root,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(color.R, color.G, color.B))
            };
            WindowChrome.SetWindowChrome(MainWindow, new WindowChrome
            {
                CaptionHeight = 0, GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0),
                ResizeBorderThickness = new Thickness(5), UseAeroCaptionButtons = false
            });
            MainWindow.Closed += (_, _) => { if (!exiting) Shutdown(); };
            MainWindow.Show();
            var environment = await CoreWebView2Environment.CreateAsync(runtime, Path.Combine(Local, "WebView2"));
            await view.EnsureCoreWebView2Async(environment);
            var web = view.CoreWebView2;
            var settings = web.Settings;
            settings.AreDevToolsEnabled = settings.AreDefaultContextMenusEnabled = false;
            settings.IsGeneralAutofillEnabled = settings.IsPasswordAutosaveEnabled = false;
            settings.AreHostObjectsAllowed = settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.IsZoomControlEnabled = settings.IsStatusBarEnabled = settings.IsBuiltInErrorPageEnabled = false;
            settings.AreDefaultScriptDialogsEnabled = false;
            settings.IsNonClientRegionSupportEnabled = true;
            web.SetVirtualHostNameToFolderMapping("sesway.invalid", assets, CoreWebView2HostResourceAccessKind.Deny);
            bool loaded = false;
            web.NavigationStarting += (_, args) =>
            {
                args.Cancel = args.Uri != Address || loaded;
                loaded = true;
            };
            web.FrameNavigationStarting += (_, args) => args.Cancel = true;
            web.NewWindowRequested += OpenTerminalWindow;
            web.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
            web.DownloadStarting += (_, args) => args.Cancel = true;
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            web.WebResourceRequested += (_, args) =>
            {
                if (args.Request.Method != "GET" || !args.Request.Uri.StartsWith("https://sesway.invalid/", StringComparison.Ordinal))
                    args.Response = environment.CreateWebResourceResponse(null, 403, "Blocked", "");
            };
            var (policy,shared) = await Task.Run(() => MachinePolicy.Load(Local));
            controller = new Controller(store, Local, message =>
            {
                var json = JsonSerializer.Serialize(message, Store.Json);
                Dispatcher.InvokeAsync(() => { if (!exiting) web.PostWebMessageAsJson(json); });
            }, new Desktop(MainWindow,rdp,passwords,appLock), policy, shared);
            appLock.Locking += controller.StopForwards;
            web.WebMessageReceived += (_, args) =>
            {
                if (args.Source != Address || exiting) return;
                var raw = args.WebMessageAsJson;
                // Let WebView2 finish its callback before opening any modal Windows dialogs.
                if (args.AdditionalObjects is { Count: > 0 } items)
                {
                    var files = items.OfType<CoreWebView2File>().Select(f => f.Path).ToArray();
                    if (files.Length == items.Count && files.Length <= 100)
                        Dispatcher.InvokeAsync(() => controller.ReceiveDrop(raw,files));
                    return;
                }
                Dispatcher.InvokeAsync(() => Dispatch(raw));
            };
            MainWindow.Closing += async (_, args) =>
            {
                if (exiting) return;
                args.Cancel = true;
                if (confirmingExit) return;
                if (controller.Active)
                {
                    confirmingExit = true;
                    try
                    {
                        var dirty = controller.Unsaved;
                        var dialog = new AppDialog(MainWindow,palette.GetProperty(store.Current.Theme),
                            Text("exitTitle"),Text(dirty ? "exitDirty" : "exitSessions"),
                            Text(dirty ? "exitDiscard" : "exitAction"),Text("cancel"));
                        if (dialog.ShowDialog() != true || (!dirty && controller.Unsaved)) return;
                    }
                    finally { confirmingExit = false; }
                }
                exiting = true;
                await Task.Yield();
                await controller.Stop();
                view.Dispose();
                Shutdown();
            };
            appLock.Start();
            appLock.Lock();
            while (appLock.IsLocked && !exiting) await Task.Delay(100);
            if (exiting) return;
            web.Navigate(Address);
#if WINDOWS_SMOKE
            await Smoke(web);
#endif
        }
#if WINDOWS_SMOKE
        catch (Exception error)
        {
            Directory.CreateDirectory(Report);
            File.WriteAllText(Path.Combine(Report, "error.txt"), error.ToString());
            exiting = true;
            Shutdown(1);
        }
#else
        catch (WebView2RuntimeNotFoundException) { Stop("runtime"); }
        catch (OperationCanceledException) { Shutdown(); }
        catch (Exception) { Stop("startup"); }
#endif
    }

    private Window? terminalWindow;
    private async void OpenTerminalWindow(object? sender,CoreWebView2NewWindowRequestedEventArgs args)
    {
        const string terminal = "https://sesway.invalid/terminal.html";
        args.Handled = true;
        if (terminalWindow != null || args.Uri != terminal || appLock.IsLocked || exiting || view.CoreWebView2.Source != Address) return;
        using var deferral = args.GetDeferral();
        var browser = new WebView2 {AllowExternalDrop=false};
        var child = new Window {Title="Sesway",Content=browser,Owner=MainWindow,Width=900,Height=600,MinWidth=390,MinHeight=300};
        void Close() => child.Close();
        try
        {
            terminalWindow = child;
            appLock.Locking += Close;
            child.Closed += (_,_) =>
            {
                terminalWindow = null;
                appLock.Locking -= Close;
                browser.Dispose();
            };
            child.Show();
            await browser.EnsureCoreWebView2Async(view.CoreWebView2.Environment);
            if (!child.IsVisible || appLock.IsLocked || exiting) return;
            var web = browser.CoreWebView2;
            web.Settings.AreHostObjectsAllowed = web.Settings.IsWebMessageEnabled = false;
            web.Settings.IsGeneralAutofillEnabled = web.Settings.IsPasswordAutosaveEnabled = false;
            web.Settings.AreDefaultScriptDialogsEnabled = false;
            web.Settings.AreDevToolsEnabled = web.Settings.AreDefaultContextMenusEnabled = false;
            web.Settings.AreBrowserAcceleratorKeysEnabled = false;
            web.SetVirtualHostNameToFolderMapping("sesway.invalid",assets,CoreWebView2HostResourceAccessKind.Deny);
            web.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
            web.WebResourceRequested += (_,e) =>
            {
                if (e.Request.Method != "GET" || !e.Request.Uri.StartsWith("https://sesway.invalid/",StringComparison.Ordinal))
                    e.Response = web.Environment.CreateWebResourceResponse(null,403,"Blocked","");
            };
            web.NewWindowRequested += (_,e) => e.Handled=true;
            web.PermissionRequested += (_,e) => e.State=CoreWebView2PermissionState.Deny;
            web.NavigationStarting += (_,e) => e.Cancel=e.Uri != terminal;
            web.FrameNavigationStarting += (_,e) => e.Cancel=true;
            web.DownloadStarting += (_,e) => e.Cancel=true;
            web.WindowCloseRequested += (_,_) => Close();
            web.DocumentTitleChanged += (_,_) => child.Title=web.DocumentTitle;
            child.Closing += (_,e) =>
            {
                if (exiting || appLock.IsLocked) return;
                view.CoreWebView2.PostWebMessageAsJson("{\"kind\":\"dock\"}");
            };
            args.NewWindow=web;
        }
        catch (Exception)
        {
            if (child.IsVisible) child.Close();
        }
    }

    private static void VerifyInterface()
    {
        using var embedded = typeof(App).Assembly.GetManifestResourceStream("Sesway.interface.sha256")
            ?? throw new InvalidDataException();
        using var reader = new StreamReader(embedded);
        var files = 0;
        while (reader.ReadLine() is {} line)
        {
            var path = Path.Combine(AppContext.BaseDirectory,line[65..].Replace('/',Path.DirectorySeparatorChar));
            using var input = File.OpenRead(path);
            if (!Convert.ToHexString(SHA256.HashData(input)).Equals(line[..64],StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            files++;
        }
        if (files == 0) throw new InvalidDataException();
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public int L,T,R,B; public int WL,WT,WR,WB; public uint Flags; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);

    private WindowState? previousState;
    private Rect previousBounds;
    // Full screen covers the whole monitor, taskbar included. A maximized window keeps the taskbar
    // above it, so the window takes the monitor's exact bounds instead, and stays above the taskbar
    // only while it is the active window.
    private void Fullscreen(bool enabled)
    {
        if (enabled == previousState.HasValue) return;
        var window = MainWindow;
        if (enabled)
        {
            previousState = window.WindowState;
            previousBounds = window.WindowState == WindowState.Normal ? new Rect(window.Left,window.Top,window.Width,window.Height) : window.RestoreBounds;
            window.WindowState = WindowState.Normal;
            window.WindowStyle = WindowStyle.None;
            window.ResizeMode = ResizeMode.NoResize;
            var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            var info = new MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(MonitorFromWindow(handle,2),ref info))
                SetWindowPos(handle,IntPtr.Zero,info.L,info.T,info.R-info.L,info.B-info.T,0x0004 | 0x0020);
            else window.WindowState = WindowState.Maximized;
            window.Topmost = window.IsActive;
            window.Activated += KeepAbove;
            window.Deactivated += KeepAbove;
        }
        else
        {
            window.Activated -= KeepAbove;
            window.Deactivated -= KeepAbove;
            window.Topmost = false;
            window.WindowStyle = WindowStyle.SingleBorderWindow;
            window.ResizeMode = ResizeMode.CanResize;
            if (!previousBounds.IsEmpty)
                (window.Left,window.Top,window.Width,window.Height) = (previousBounds.Left,previousBounds.Top,previousBounds.Width,previousBounds.Height);
            window.WindowState = previousState!.Value;
            previousState = null;
        }
    }

    private void KeepAbove(object? sender,EventArgs e) => MainWindow.Topmost = MainWindow.IsActive;

    private void Dispatch(string raw)
    {
        if (exiting || raw.Length > Controller.MessageLimit) return;
        JsonElement message;
        try { message = JsonSerializer.Deserialize<JsonElement>(raw, Store.Json); }
        catch (JsonException) { return; }
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("op", out var op)
            || op.ValueKind != JsonValueKind.String) return;
        switch (op.GetString())
        {
            case "fullscreen": Fullscreen(message.GetProperty("enabled").GetBoolean()); break;
            case "minimize": MainWindow.WindowState = WindowState.Minimized; break;
            case "maximize":
                MainWindow.WindowState = MainWindow.WindowState == WindowState.Normal
                    ? WindowState.Maximized : WindowState.Normal;
                break;
            case "quit": MainWindow.Close(); break;
            default: controller.Receive(message); break;
        }
    }

    private async Task<T> Read<T>(string name) =>
        JsonSerializer.Deserialize<T>(await File.ReadAllTextAsync(Path.Combine(assets, name)))!;

    private void Stop(string code)
    {
        var body = messages.GetValueOrDefault(code,"Sesway");
        try
        {
            new AppDialog(MainWindow,palette.GetProperty(store.Current.Theme),Text("startupTitle"),body,Text("close"),null).ShowDialog();
        }
        catch
        {
            // Even a damaged or unverifiable interface must be able to report startup failure.
            MessageBox.Show(body,"Sesway",MessageBoxButton.OK,MessageBoxImage.Error);
        }
        Shutdown(1);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }
}
