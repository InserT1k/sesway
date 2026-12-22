using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using AppKit;
using CoreGraphics;
using Foundation;
using ObjCRuntime;
using Sesway.App;
using Sesway.Core;
using WebKit;

namespace Sesway.Mac;

// The macOS window: AppKit with one WKWebView that shows the shared web interface.
// It mirrors App.xaml.cs on Windows and Host.cs on Linux: the same interface hash check, the
// same single origin, no navigation away, no downloads, no permissions, no developer tools,
// no context menu, and messages accepted only from the main page.
internal sealed class Host
{
    public const string Scheme = "sesway";
    private const string Origin = "sesway://app/";
    private const string Address = Origin + "index.html";
    private const string Terminal = Origin + "terminal.html";
    // The page draws its own title bar; the traffic lights sit inside it, centred on its 48 px.
    private const double HeaderHeight = 48;
    public static readonly string Assets = Path.Combine(NSBundle.MainBundle.ResourcePath,"web");

    private NSWindow? window;
    private SeswayWebView view = null!;
    private Store store = null!;
    private KeyProtector keys = null!;
    private PasswordSafe passwords = null!;
    private Controller controller = null!;
    private MacDesktop desktop = null!;
    private LockScreen lockScreen = null!;
    private FileStream? instance;
    private Dictionary<string,string> uk = [], en = [];
    private JsonElement palette;
    private string theme = "", menuLanguage = "";
    private bool exiting, confirmingExit, loaded;
    private readonly List<IDisposable> observers = [];
    public string Language => store?.Current.Language ?? (CultureLanguage() == "en" ? "en" : "uk");
    public string Text(string key) => (Language == "en" ? en : uk).GetValueOrDefault(key,key);
    public string Local { get; private set; } = "";
    public bool Exiting => exiting;
    public NSWindow? Window => window;
    public WKWebView View => view;
    public LockScreen Lock => lockScreen;
#if MAC_SMOKE
    public string SmokeAccount { get; } = "smoke-" + Guid.NewGuid().ToString("N");
#endif

    public void Present()
    {
        if (window == null) return;
        if (window.IsMiniaturized) window.Deminiaturize(null);
        window.MakeKeyAndOrderFront(null);
    }

    private static readonly bool tracing = Environment.GetEnvironmentVariable("SESWAY_TRACE") == "1";
    internal static void Trace(string text)
    {
        if (tracing) Console.Error.WriteLine("sesway: " + text);
    }

    // macOS keeps the language order in its own settings; GUI apps get no LANG variable.
    private static string CultureLanguage()
    {
        try { return new CultureInfo(NSLocale.PreferredLanguages.FirstOrDefault() ?? "en").TwoLetterISOLanguageName; }
        catch (CultureNotFoundException) { return "en"; }
    }

    public async void Start()
    {
        try
        {
            Trace("start");
            VerifyInterface();
            uk = Read<Dictionary<string,string>>("uk.json");
            en = Read<Dictionary<string,string>>("en.json");
            palette = Read<JsonElement>("tokens.json");
#if MAC_SMOKE
            Local = MacFolders.Private(Path.Combine(Path.GetTempPath(),"sesway-smoke-" + Guid.NewGuid().ToString("N")));
            var roaming = Local;
            var account = SmokeAccount;
#else
            Local = MacFolders.Local;
            var roaming = MacFolders.Roaming;
            var account = "data-protection";
#endif
            try { instance = File.Open(Path.Combine(Local,"instance"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
            catch (IOException) { await Stop(Text("running")); return; }
            Trace("keys");
            try { keys = await Task.Run(() => KeyProtector.Open(Local,account)); }
            catch (Exception error) when (error is IOException or CryptographicException or UnauthorizedAccessException)
            {
                Trace(error.Message);
                await Stop(Texts.Get("keychainMissing",Language));
                return;
            }
            CultureInfo culture;
            try { culture = new CultureInfo(NSLocale.PreferredLanguages.FirstOrDefault() ?? "en"); }
            catch (CultureNotFoundException) { culture = CultureInfo.InvariantCulture; }
            store = new Store(roaming,keys.Protect,keys.Unprotect,InterfaceLanguage.Initial(null,culture));
            await Task.Run(() => store.Load(() => Ask(Text("recoverTitle"),Text("recover"),Text("recoverAction"),Text("cancel")).GetAwaiter().GetResult()));
            passwords = new PasswordSafe(Local,keys.Protect,keys.Unprotect);
            Trace("loaded");
            BuildWindow();
            Trace("window");
            var (policy,shared) = await Task.Run(() => MacPolicy.Load(Local));
            desktop = new MacDesktop(this,passwords,lockScreen,keys,Local);
            controller = new Controller(store,Local,Send,desktop,policy,shared);
            lockScreen.Locking += controller.StopForwards;
            Trace("controller");
            lockScreen.Start();
            lockScreen.Lock();
            while (lockScreen.IsLocked && !exiting) await Task.Delay(100);
            if (exiting) return;
            view.LoadRequest(new NSUrlRequest(new NSUrl(Address)));
            Trace("navigate");
#if MAC_SMOKE
            await Smoke.Run(this,view,store,Local);
#endif
        }
#if MAC_SMOKE
        catch (Exception error)
        {
            Console.Error.WriteLine("SMOKE FAIL " + error);
            Environment.Exit(1);
        }
#else
        catch (OperationCanceledException) { Quit(); }
        catch (Exception error)
        {
            Trace(error.ToString());
            await Stop(Texts.Get("startupMac",Language));
        }
#endif
    }

    public NSColor Color(string key)
    {
        var colors = palette.GetProperty(store.Current.Theme);
        var hex = colors.TryGetProperty(key,out var value) ? value.GetString() ?? "" : "";
        if (hex.Length != 7 || hex[0] != '#' || !int.TryParse(hex[1..],NumberStyles.HexNumber,null,out var rgb)) return NSColor.Gray;
        return NSColor.FromSrgb(((rgb >> 16) & 255) / 255f,((rgb >> 8) & 255) / 255f,(rgb & 255) / 255f,1);
    }

    private void BuildWindow()
    {
        var style = NSWindowStyle.Titled | NSWindowStyle.Closable | NSWindowStyle.Miniaturizable | NSWindowStyle.Resizable | NSWindowStyle.FullSizeContentView;
        window = new NSWindow(new CGRect(0,0,1280,800),style,NSBackingStore.Buffered,false)
        {
            Title = "Sesway",
            TitlebarAppearsTransparent = true,
            TitleVisibility = NSWindowTitleVisibility.Hidden,
            MinSize = new CGSize(390,480),
            CollectionBehavior = NSWindowCollectionBehavior.FullScreenPrimary,
            TabbingMode = NSWindowTabbingMode.Disallowed,
        };
        window.ReleaseWhenClosed(false);
        window.Center();
        window.FrameAutosaveName = "Sesway";
        window.Delegate = new WindowDelegate(this);
        view = CreateView(new WKWebViewConfiguration(),main: true);
        lockScreen = new LockScreen(this,passwords,store);
        ApplyTheme();
        window.ContentView = view;
        window.MakeKeyAndOrderFront(null);
        PlaceTrafficLights();
    }

    // Window background, native control appearance and lock screen follow the Sesway theme.
    private void ApplyTheme()
    {
        if (store.Current.Language != menuLanguage) AppDelegate.Translate(menuLanguage = store.Current.Language);
        if (window == null || store.Current.Theme == theme) return;
        theme = store.Current.Theme;
        window.Appearance = NSAppearance.GetAppearance(theme == "dark" ? NSAppearance.NameDarkAqua : NSAppearance.NameAqua);
        window.BackgroundColor = Color("surface.1");
        view.UnderPageBackgroundColor = Color("surface.1");
        lockScreen.ApplyTheme();
    }

    // Moves the close, minimise and zoom buttons down into the page's own header.
    public void PlaceTrafficLights()
    {
        if (window == null || window.StyleMask.HasFlag(NSWindowStyle.FullScreenWindow)) return;
        var buttons = new[] { NSWindowButton.CloseButton,NSWindowButton.MiniaturizeButton,NSWindowButton.ZoomButton }
            .Select(window.StandardWindowButton).ToArray();
        if (buttons.Any(b => b == null) || buttons[0].Superview?.Superview is not { } container) return;
        // The title bar container spans the whole header; clicks still reach the page under it.
        var frame = container.Frame;
        frame.Height = (System.Runtime.InteropServices.NFloat)HeaderHeight;
        frame.Y = window.Frame.Height - frame.Height;
        container.Frame = frame;
        if (buttons[0].Superview is { } titlebar) titlebar.Frame = container.Bounds;
        // Centre of the header, in window coordinates.
        var middle = window.ContentView!.ConvertPointToView(new CGPoint(0,window.ContentView.IsFlipped ? HeaderHeight / 2 : window.ContentView.Frame.Height - HeaderHeight / 2),null);
        var x = 18.0;
        foreach (var button in buttons)
        {
            var target = button.Superview!.ConvertPointFromView(middle,null);
            button.SetFrameOrigin(new CGPoint(x,target.Y - button.Frame.Height / 2));
            x += button.Frame.Width + 6;
        }
    }

    // Lets the page leave room for the traffic lights except in full screen, where they hide.
    public void FullScreenChanged(bool full)
    {
        if (!full) PlaceTrafficLights();
        Evaluate("document.documentElement.classList.toggle('macFull'," + (full ? "true" : "false") + ")");
    }

    private SeswayWebView CreateView(WKWebViewConfiguration configuration, bool main)
    {
        if (main)
        {
            configuration.SetUrlSchemeHandler(new SchemeHandler(),Scheme);
            var content = configuration.UserContentController;
            content.AddUserScript(new WKUserScript(new NSString(Bridge),WKUserScriptInjectionTime.AtDocumentStart,true));
            content.AddScriptMessageHandler(new MessageHandler(this),"sesway");
            var preferences = configuration.Preferences;
            preferences.JavaScriptCanOpenWindowsAutomatically = true;
            preferences.TabFocusesLinks = false;
            configuration.MediaTypesRequiringUserActionForPlayback = WKAudiovisualMediaTypes.All;
            configuration.SuppressesIncrementalRendering = false;
        }
        var web = new SeswayWebView(CGRect.Empty,configuration)
        {
            AllowsBackForwardNavigationGestures = false,
            AllowsMagnification = false,
            AllowsLinkPreview = false,
            NavigationDelegate = new NavigationDelegate(this,main),
            UIDelegate = new UiDelegate(this),
            AutoresizingMask = NSViewResizingMask.WidthSizable | NSViewResizingMask.HeightSizable,
        };
        if (OperatingSystem.IsMacOSVersionAtLeast(13,3)) web.Inspectable = false;
        return web;
    }

    // Exposes window.chrome.webview, the WebView2 bridge the interface was written for, and
    // leaves room in the page's header for the traffic lights.
    private const string Bridge = """
        (() => {
          'use strict';
          const handler = window.webkit.messageHandlers.sesway;
          const target = new EventTarget();
          const webview = Object.freeze({
            postMessage(data) { handler.postMessage(JSON.stringify(data)); },
            // Dropped files carry no path in WebKit. Uploads use the file picker on macOS.
            postMessageWithAdditionalObjects() { },
            addEventListener(type, listener, options) { target.addEventListener(type, listener, options); },
            removeEventListener(type, listener, options) { target.removeEventListener(type, listener, options); }
          });
          Object.defineProperty(window, 'chrome', { value: Object.freeze({ webview }) });
          Object.defineProperty(window, '__seswayReceive', { value: data => target.dispatchEvent(new MessageEvent('message', { data })) });
          const style = document.createElement('style');
          style.textContent = `
            html[data-os=macos] header button.caption { display:none; }
            html[data-os=macos]:not(.macFull) header { padding-left:84px; }
            html[data-os=macos]:not(.macFull) header .brand { width:calc(var(--sidebar) - 136px); min-width:96px; }
          `;
          (document.head || document.documentElement).appendChild(style);
          // The title bar is part of the page: dragging it moves the window, a double click zooms.
          const free = 'button,input,select,textarea,a,label,[role=button],[contenteditable],.address,.tab';
          addEventListener('mousedown', e => {
            if (e.button === 0 && e.detail === 1 && e.target.closest?.('header') && !e.target.closest(free))
              handler.postMessage(JSON.stringify({ op: 'windowDrag' }));
          }, true);
          addEventListener('dblclick', e => {
            if (e.target.closest?.('header') && !e.target.closest(free))
              handler.postMessage(JSON.stringify({ op: 'maximize' }));
          }, true);
        })();
        """;

    private static readonly Dictionary<string,string> Types = new()
    {
        [".html"] = "text/html", [".js"] = "text/javascript", [".css"] = "text/css", [".json"] = "application/json",
        [".woff2"] = "font/woff2", [".svg"] = "image/svg+xml", [".png"] = "image/png", [".txt"] = "text/plain"
    };

    // Serves the interface folder under sesway://app/ for GET requests only.
    private sealed class SchemeHandler : NSObject, IWKUrlSchemeHandler
    {
        [Export("webView:startURLSchemeTask:")]
        public void StartUrlSchemeTask(WKWebView webView, IWKUrlSchemeTask urlSchemeTask)
        {
            var url = urlSchemeTask.Request.Url;
            try
            {
                var uri = new Uri(url.AbsoluteString ?? throw new FileNotFoundException());
                if (urlSchemeTask.Request.HttpMethod is not (null or "GET") || uri.Host != "app") throw new UnauthorizedAccessException();
                var relative = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/');
                var full = Path.GetFullPath(Path.Combine(Assets,relative));
                if (!full.StartsWith(Assets + Path.DirectorySeparatorChar,StringComparison.Ordinal) || !File.Exists(full)
                    || !Types.TryGetValue(Path.GetExtension(full),out var type))
                    throw new FileNotFoundException();
                var bytes = File.ReadAllBytes(full);
                var headers = new NSDictionary("Content-Type",type,"Content-Length",bytes.Length.ToString(CultureInfo.InvariantCulture),
                    "Cache-Control","no-store","X-Content-Type-Options","nosniff");
                urlSchemeTask.DidReceiveResponse(new NSHttpUrlResponse(url,200,"HTTP/1.1",headers));
                urlSchemeTask.DidReceiveData(NSData.FromArray(bytes));
                urlSchemeTask.DidFinish();
            }
            catch (Exception)
            {
                urlSchemeTask.DidFailWithError(new NSError(NSError.NSUrlErrorDomain,(nint)(long)NSUrlError.FileDoesNotExist));
            }
        }

        [Export("webView:stopURLSchemeTask:")]
        public void StopUrlSchemeTask(WKWebView webView, IWKUrlSchemeTask urlSchemeTask) { }
    }

    private sealed class MessageHandler(Host host) : NSObject, IWKScriptMessageHandler
    {
        public void DidReceiveScriptMessage(WKUserContentController userContentController, WKScriptMessage message)
        {
            // Only the main page, never the detached terminal window or a frame.
            if (host.exiting || !message.FrameInfo.MainFrame || message.WebView != host.view
                || host.view.Url?.AbsoluteString != Address || message.Body is not NSString raw) return;
            host.Dispatch(raw.ToString());
        }
    }

    private sealed class NavigationDelegate(Host host, bool main) : WKNavigationDelegate
    {
        public override void DecidePolicy(WKWebView webView, WKNavigationAction navigationAction, Action<WKNavigationActionPolicy> decisionHandler)
        {
            var uri = navigationAction.Request.Url?.AbsoluteString;
            var allowed = main ? uri == Address && !host.loaded : uri == Terminal;
            if (allowed && main) host.loaded = true;
            decisionHandler(allowed ? WKNavigationActionPolicy.Allow : WKNavigationActionPolicy.Cancel);
        }

        // Nothing is ever downloaded: a response the view cannot show is dropped.
        public override void DecidePolicy(WKWebView webView, WKNavigationResponse navigationResponse, Action<WKNavigationResponsePolicy> decisionHandler) =>
            decisionHandler(navigationResponse.CanShowMimeType ? WKNavigationResponsePolicy.Allow : WKNavigationResponsePolicy.Cancel);

        // If the page process dies, the window would stay empty; start the interface again.
        public override void ContentProcessDidTerminate(WKWebView webView)
        {
            if (!main || host.exiting) return;
            host.loaded = false;
            webView.LoadRequest(new NSUrlRequest(new NSUrl(Address)));
        }
    }

    private sealed class UiDelegate(Host host) : WKUIDelegate
    {
        public override WKWebView? CreateWebView(WKWebView webView, WKWebViewConfiguration configuration, WKNavigationAction navigationAction, WKWindowFeatures windowFeatures) =>
            webView == host.view ? host.OpenTerminalWindow(configuration,navigationAction) : null;

        public override void DidClose(WKWebView webView) => webView.Window?.Close();

        public override void RunJavaScriptAlertPanel(WKWebView webView, string message, WKFrameInfo frame, Action completionHandler) => completionHandler();
        public override void RunJavaScriptConfirmPanel(WKWebView webView, string message, WKFrameInfo frame, Action<bool> completionHandler) => completionHandler(false);

        public override void RunOpenPanel(WKWebView webView, WKOpenPanelParameters parameters, WKFrameInfo frame, Action<NSUrl[]> completionHandler)
        {
            var panel = NSOpenPanel.OpenPanel;
            panel.AllowsMultipleSelection = parameters.AllowsMultipleSelection;
            panel.CanChooseDirectories = false;
            panel.CanChooseFiles = true;
            completionHandler(panel.RunModal() == (nint)(long)NSModalResponse.OK ? panel.Urls : null!);
        }

        public override void RequestMediaCapturePermission(WKWebView webView, WKSecurityOrigin origin, WKFrameInfo frame, WKMediaCaptureType type, Action<WKPermissionDecision> decisionHandler) =>
            decisionHandler(WKPermissionDecision.Deny);
    }

    private NSWindow? terminalWindow;
    private WKWebView? OpenTerminalWindow(WKWebViewConfiguration configuration, WKNavigationAction action)
    {
        if (terminalWindow != null || lockScreen.IsLocked || exiting || window == null || action.Request.Url?.AbsoluteString != Terminal) return null;
        var browser = CreateView(configuration,main: false);
        var child = new NSWindow(new CGRect(0,0,900,600),
            NSWindowStyle.Titled | NSWindowStyle.Closable | NSWindowStyle.Miniaturizable | NSWindowStyle.Resizable,NSBackingStore.Buffered,false)
        {
            Title = "Sesway",
            ContentView = browser,
            BackgroundColor = Color("surface.1"),
            Appearance = window.Appearance,
            TabbingMode = NSWindowTabbingMode.Disallowed,
        };
        child.ReleaseWhenClosed(false);
        child.Center();
        terminalWindow = child;
        void Close() => child.Close();
        lockScreen.Locking += Close;
        var title = browser.AddObserver("title",NSKeyValueObservingOptions.New,_ => child.Title = browser.Title ?? "Sesway");
        child.Delegate = new ChildDelegate(() =>
        {
            title.Dispose();
            terminalWindow = null;
            lockScreen.Locking -= Close;
            if (!exiting && !lockScreen.IsLocked) Send(new { kind = "dock" });
        });
        child.MakeKeyAndOrderFront(null);
        return browser;
    }

    private sealed class ChildDelegate(Action closed) : NSWindowDelegate
    {
        public override void WillClose(NSNotification notification) => closed();
    }

    private sealed class WindowDelegate(Host host) : NSWindowDelegate
    {
        public override bool WindowShouldClose(NSObject sender)
        {
            if (host.exiting) return true;
            _ = host.Close();
            return false;
        }

        public override void DidResize(NSNotification notification) => host.PlaceTrafficLights();
        public override void DidEnterFullScreen(NSNotification notification) => host.FullScreenChanged(true);
        public override void DidExitFullScreen(NSNotification notification) => host.FullScreenChanged(false);
    }

    public void Send(object message)
    {
        var json = JsonSerializer.Serialize(message,Store.Json);
        NSApplication.SharedApplication.BeginInvokeOnMainThread(() =>
        {
            if (!exiting) Evaluate("window.__seswayReceive(" + json + ")");
        });
    }

    private void Evaluate(string script) => view.EvaluateJavaScript(script,(_,_) => { });

    private void Dispatch(string raw)
    {
        if (exiting || raw.Length > Controller.MessageLimit || window == null) return;
        JsonElement message;
        try { message = JsonSerializer.Deserialize<JsonElement>(raw,Store.Json); }
        catch (JsonException) { return; }
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("op",out var op) || op.ValueKind != JsonValueKind.String) return;
        switch (op.GetString())
        {
            case "fullscreen":
                var full = window.StyleMask.HasFlag(NSWindowStyle.FullScreenWindow);
                if (message.TryGetProperty("enabled",out var enabled) && enabled.ValueKind is JsonValueKind.True or JsonValueKind.False
                    && enabled.GetBoolean() != full) window.ToggleFullScreen(null);
                break;
            case "minimize": window.Miniaturize(null); break;
            case "maximize": window.Zoom(null); break;
            case "windowDrag":
                // The mouse-down that started this message is still the application's current event.
                if (NSApplication.SharedApplication.CurrentEvent is { } current
                    && current.Type is NSEventType.LeftMouseDown or NSEventType.LeftMouseDragged)
                    window.PerformWindowDrag(current);
                break;
            case "quit": _ = Close(); break;
            default:
                controller.Receive(message);
                // Theme and language can change from the page; keep the native parts in step.
                NSApplication.SharedApplication.BeginInvokeOnMainThread(ApplyTheme);
                break;
        }
    }

    public async Task Close()
    {
        if (exiting || confirmingExit) return;
        if (controller?.Active == true)
        {
            confirmingExit = true;
            try
            {
                var dirty = controller.Unsaved;
                if (!await Ask(Text("exitTitle"),Text(dirty ? "exitDirty" : "exitSessions"),Text(dirty ? "exitDiscard" : "exitAction"),Text("cancel"))
                    || (!dirty && controller.Unsaved)) return;
            }
            finally { confirmingExit = false; }
        }
        exiting = true;
        if (controller != null) await controller.Stop();
        Quit();
    }

    private void Quit()
    {
        exiting = true;
        instance?.Dispose();
        foreach (var observer in observers) observer.Dispose();
        terminalWindow?.Close();
        NSApplication.SharedApplication.Terminate(NSApplication.SharedApplication);
    }

    public static void Activate()
    {
        if (OperatingSystem.IsMacOSVersionAtLeast(14)) NSApplication.SharedApplication.Activate();
        else NSApplication.SharedApplication.ActivateIgnoringOtherApps(true);
    }

    private static void OnMain(Action action)
    {
        if (NSThread.IsMain) action();
        else NSApplication.SharedApplication.BeginInvokeOnMainThread(action);
    }

    // Modal question. Safe to call from any thread; the alert runs on the main thread, as a
    // sheet on the Sesway window once it exists.
    public Task<bool> Ask(string heading, string body, string accept, string? cancel)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        NSApplication.SharedApplication.BeginInvokeOnMainThread(() =>
        {
            try
            {
                var alert = new NSAlert { MessageText = heading, InformativeText = body, AlertStyle = NSAlertStyle.Informational };
                alert.AddButton(accept);
                if (cancel != null)
                {
                    var no = alert.AddButton(cancel);
                    no.KeyEquivalent = "\u001b";
                }
                if (window is { IsVisible: true })
                    alert.BeginSheetForResponse(window,response => result.TrySetResult(response == (nint)(long)NSAlertButtonReturn.First));
                else
                {
                    Activate();
                    result.TrySetResult(alert.RunModal() == (nint)(long)NSAlertButtonReturn.First);
                }
            }
            catch (Exception) { result.TrySetResult(false); }
        });
        return result.Task;
    }

    // Passphrase prompt for OpenSSH tools. Returns null when the user cancels.
    public Task<string?> Secret(string prompt)
    {
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        OnMain(() =>
        {
            if (window == null || lockScreen.IsLocked)
            {
                result.TrySetResult(null);
                return;
            }
            var alert = new NSAlert { MessageText = "Sesway", InformativeText = prompt };
            alert.AddButton("OK");
            alert.AddButton(Text("cancel")).KeyEquivalent = "\u001b";
            var field = new NSSecureTextField(new CGRect(0,0,300,24));
            alert.AccessoryView = field;
            alert.Window.InitialFirstResponder = field;
            void Cancel()
            {
                if (alert.Window.SheetParent is { } parent) parent.EndSheet(alert.Window,NSModalResponse.Cancel);
            }
            lockScreen.Locking += Cancel;
            alert.BeginSheetForResponse(window,response =>
            {
                lockScreen.Locking -= Cancel;
                result.TrySetResult(response == (nint)(long)NSAlertButtonReturn.First ? field.StringValue : null);
                field.StringValue = "";
            });
        });
        return result.Task;
    }

    private async Task Stop(string text)
    {
        await Ask(Text("startupTitle"),text,Text("close"),null);
        Quit();
    }

    private static T Read<T>(string name) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(Assets,name)))!;

    private static void VerifyInterface()
    {
        using var embedded = typeof(Host).Assembly.GetManifestResourceStream("Sesway.interface.sha256")
            ?? throw new InvalidDataException();
        using var reader = new StreamReader(embedded);
        var files = 0;
        while (reader.ReadLine() is { } line)
        {
            // Lines are "<hash> web/<file>"; the files sit in Contents/Resources/web.
            using var input = File.OpenRead(Path.Combine(NSBundle.MainBundle.ResourcePath,line[65..]));
            if (!Convert.ToHexString(SHA256.HashData(input)).Equals(line[..64],StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            files++;
        }
        if (files == 0) throw new InvalidDataException();
    }
}

// WKWebView without its built-in context menu (Reload, Back, Look Up, Share…).
[Register("SeswayWebView")]
internal sealed class SeswayWebView : WKWebView
{
    public SeswayWebView(CGRect frame, WKWebViewConfiguration configuration) : base(frame,configuration) { }
    private SeswayWebView(NativeHandle handle) : base(handle) { }

    public override void WillOpenMenu(NSMenu menu, NSEvent @event)
    {
        menu.RemoveAllItems();
        base.WillOpenMenu(menu,@event);
    }
}
