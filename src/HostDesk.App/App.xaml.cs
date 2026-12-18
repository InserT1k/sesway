using System.IO;
using System.Security.Cryptography;
using System.Windows.Controls;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;
using HostDesk.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Color = System.Drawing.Color;

namespace HostDesk.App;

public partial class App : Application
{
    private const string Address = "https://hostdesk.invalid/index.html";
#if WINDOWS_SMOKE
    private static readonly string Local = Path.Combine(Path.GetTempPath(), "HostDesk-Test-" + Guid.NewGuid());
    private readonly Store store = EncryptedStore(Local);
#else
    private static readonly string Local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HostDesk");
    private readonly Store store = EncryptedStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HostDesk"));
#endif
    private static Store EncryptedStore(string path) => new(path,
        bytes => ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser),
        bytes => ProtectedData.Unprotect(bytes,null,DataProtectionScope.CurrentUser));
    private readonly string assets = Path.Combine(AppContext.BaseDirectory, "web");
    private FileStream? instance;
    private Dictionary<string,string> messages = [];
    private WebView2 view = null!;
    private Controller controller = null!;
    private bool exiting;
    private EmbeddedRdp rdp = null!;
    private AppLock appLock = null!;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
#if WINDOWS_SMOKE
        if (Environment.GetEnvironmentVariable("HOSTDESK_SMOKE_SIGNED") is { } signedPackage)
        {
            await TestSignedUpdate(signedPackage);
            return;
        }
#endif
        try
        {
            messages = await Read<Dictionary<string,string>>("uk.json");
            Directory.CreateDirectory(Local);
            try { instance = File.Open(Path.Combine(Local, "instance"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { Stop("running"); return; }
            await Task.Run(() => store.Load(() => Dispatcher.Invoke(() =>
                MessageBox.Show(messages["recover"], "HostDesk", MessageBoxButton.YesNo,
                    MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)));
            messages = await Read<Dictionary<string,string>>(store.Current.Language + ".json");
            // Do not inherit debug pipes, browser flags or a different browser/profile directory.
            foreach (var key in new[] { "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS","WEBVIEW2_PIPE_FOR_SCRIPT_DEBUGGER",
                "WEBVIEW2_WAIT_FOR_SCRIPT_DEBUGGER","WEBVIEW2_BROWSER_EXECUTABLE_FOLDER","WEBVIEW2_USER_DATA_FOLDER" })
                Environment.SetEnvironmentVariable(key,null);
            var runtime = await Task.Run(() => BundledBrowser.Prepare(AppContext.BaseDirectory));
            CoreWebView2Environment.GetAvailableBrowserVersionString(runtime);
            var colors = await Read<JsonElement>("tokens.json");
            var background = colors.GetProperty(store.Current.Theme).GetProperty("surface.1").GetString()!;
            var color = Color.FromArgb(Convert.ToInt32(background[1..], 16) | unchecked((int)0xff000000));
            view = new WebView2 { DefaultBackgroundColor = color, AllowExternalDrop = true };
            var root = new Grid { Children = { view } };
            rdp = new EmbeddedRdp(root);
            var passwords = new PasswordSafe(Local,
                bytes => ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser),
                bytes => ProtectedData.Unprotect(bytes,null,DataProtectionScope.CurrentUser));
            var uk = await Read<Dictionary<string,string>>("uk.json");
            var en = await Read<Dictionary<string,string>>("en.json");
            appLock = new AppLock(root,view,rdp,passwords,store,key => (store.Current.Language == "uk" ? uk : en)[key]);
            MainWindow = new Window
            {
                Title = "HostDesk", Width = 1280, Height = 800, MinWidth = 390, MinHeight = 480,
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
            web.SetVirtualHostNameToFolderMapping("hostdesk.invalid", assets, CoreWebView2HostResourceAccessKind.Deny);
            bool loaded = false;
            web.NavigationStarting += (_, args) =>
            {
                args.Cancel = args.Uri != Address || loaded;
                loaded = true;
            };
            web.FrameNavigationStarting += (_, args) => args.Cancel = true;
            web.NewWindowRequested += (_, args) => args.Handled = true;
            web.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
            web.DownloadStarting += (_, args) => args.Cancel = true;
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            web.WebResourceRequested += (_, args) =>
            {
                if (args.Request.Method != "GET" || !args.Request.Uri.StartsWith("https://hostdesk.invalid/", StringComparison.Ordinal))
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
                if (controller.Active && MessageBox.Show(MainWindow, messages[controller.Unsaved ? "closeDirty" : "closeAll"], "HostDesk",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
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

    private void Dispatch(string raw)
    {
        if (exiting || raw.Length > 5_000_000) return;
        JsonElement message;
        try { message = JsonSerializer.Deserialize<JsonElement>(raw, Store.Json); }
        catch (JsonException) { return; }
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("op", out var op)
            || op.ValueKind != JsonValueKind.String) return;
        switch (op.GetString())
        {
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
        MessageBox.Show(messages.GetValueOrDefault(code, "HostDesk"), "HostDesk", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }
}
