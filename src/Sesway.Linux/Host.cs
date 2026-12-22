using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Sesway.App;
using Sesway.Core;

namespace Sesway.Linux;

// The Linux window: GTK 4 with one WebKitGTK view that shows the shared web interface.
// It mirrors App.xaml.cs on Windows: the same interface hash check, the same single origin,
// no navigation away, no downloads, no permissions, no developer tools, and messages
// accepted only from the main page.
internal sealed class Host(Gtk.Application application)
{
    public const string Scheme = "sesway";
    private const string Origin = "sesway://app/";
    private const string Address = Origin + "index.html";
    private const string Terminal = Origin + "terminal.html";
    private static readonly string Assets = Path.Combine(AppContext.BaseDirectory,"web");

    private Gtk.ApplicationWindow window = null!;
    private Gtk.Stack stack = null!;
    private WebKit.WebView view = null!;
    private Store store = null!;
    private KeyProtector keys = null!;
    private PasswordSafe passwords = null!;
    private Controller controller = null!;
    private LinuxDesktop desktop = null!;
    private LockScreen lockScreen = null!;
    private Gtk.Overlay layer = null!;
    private FileStream? instance;
    private Dictionary<string,string> uk = [], en = [];
    private JsonElement palette;
    private bool exiting, confirmingExit, loaded;
    internal LinuxDesktop Desktop => desktop;
    public string Text(string key) => (store?.Current.Language == "en" ? en : uk).GetValueOrDefault(key,key);
    public string Local { get; private set; } = "";

    public void Present() => window?.Present();
    internal LockScreen Locker => lockScreen;
    internal PasswordSafe Safe => passwords;

    private static readonly bool tracing = Environment.GetEnvironmentVariable("SESWAY_TRACE") == "1";
    internal static void Trace(string text)
    {
        if (tracing) Console.Error.WriteLine("sesway: " + text);
    }

    public static bool InVirtualMachine()
    {
        try
        {
            var vendor = File.Exists("/sys/class/dmi/id/sys_vendor") ? File.ReadAllText("/sys/class/dmi/id/sys_vendor") : "";
            return vendor.Contains("QEMU") || vendor.Contains("VMware") || vendor.Contains("innotek") || vendor.Contains("Microsoft Corporation");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    public async void Start()
    {
        // Keep the application alive while startup awaits work and before the window exists.
        application.Hold();
        try
        {
            Trace("start");
            VerifyInterface();
            uk = Read<Dictionary<string,string>>("uk.json");
            en = Read<Dictionary<string,string>>("en.json");
            palette = Read<JsonElement>("tokens.json");
#if LINUX_SMOKE
            Local = LinuxFolders.Private(Path.Combine(Path.GetTempPath(),"sesway-smoke-" + Guid.NewGuid().ToString("N")));
            var roaming = Local;
#else
            Local = LinuxFolders.Local;
            var roaming = LinuxFolders.Roaming;
#endif
            try { instance = File.Open(Path.Combine(Local,"instance"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
            catch (IOException) { await Stop("running"); return; }
            Trace("keys");
            try { keys = KeyProtector.Open(Local); }
            catch (Exception error) when (error is IOException or CryptographicException or UnauthorizedAccessException)
            {
                await Stop("keyringMissing");
                return;
            }
            if (keys.Backend == "file") new Journal(Local).Write("keyring","fileKey");
            Trace("store " + keys.Backend);
            store = new Store(roaming,keys.Protect,keys.Unprotect,
                InterfaceLanguage.Initial(null,CultureInfo.CurrentUICulture));
            await Task.Run(() => { store.Load(() => Ask(Text("recoverTitle"),Text("recover"),Text("recoverAction"),Text("cancel")).GetAwaiter().GetResult()); Trace("store loaded"); });
            passwords = new PasswordSafe(Local,keys.Protect,keys.Unprotect);
            Trace("loaded");
            BuildWindow();
            Trace("window");
            var (policy,shared) = await Task.Run(() => LinuxPolicy.Load(Local));
            desktop = new LinuxDesktop(this,window,layer,passwords,lockScreen,keys,Local);
            controller = new Controller(store,Local,Send,desktop,policy,shared);
            lockScreen.Locking += controller.StopForwards;
            Trace("controller");
            lockScreen.Start();
            SessionWatcher.Start(lockScreen.Lock);
            lockScreen.Lock();
            while (lockScreen.IsLocked && !exiting) await Task.Delay(100);
            if (exiting) return;
            view.LoadUri(Address);
            Trace("navigate");
#if LINUX_SMOKE
            await Smoke.Run(this,view,store,Local);
#endif
        }
#if LINUX_SMOKE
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
            await Stop("startupLinux");
        }
#endif
    }

    private void BuildWindow()
    {
        window = Gtk.ApplicationWindow.New(application);
        window.SetTitle("Sesway");
        window.SetIconName("com.sesway.Sesway");
        window.SetDefaultSize(1280,800);
        window.SetSizeRequest(390,480);
        // The interface draws its own title bar. An empty title widget keeps the client-side
        // decorations (resize edges, shadow) without a second bar above it.
        window.SetTitlebar(Gtk.Box.New(Gtk.Orientation.Horizontal,0));
        Style();
        view = CreateView(null);
        stack = Gtk.Stack.New();
        // RDP desktops are laid over the page (see RdpView).
        layer = Gtk.Overlay.New();
        layer.SetChild(view);
        stack.AddNamed(layer,"web");
        lockScreen = new LockScreen(stack,view,passwords,store,Text,window);
        window.SetChild(stack);
        TrackPointer();
        window.OnCloseRequest += (_,_) =>
        {
            if (exiting) return false;
            _ = Close();
            return true;
        };
        window.Present();
        application.Release();
    }

    private void Style()
    {
        var colors = palette.GetProperty(store.Current.Theme);
        string Color(string key) => colors.TryGetProperty(key,out var value) ? value.GetString() ?? "currentColor" : "currentColor";
        var css = Gtk.CssProvider.New();
        css.LoadFromString($$"""
            window, stack, .sesway-lock { background-color: {{Color("surface.1")}}; color: {{Color("text.primary")}}; }
            .sesway-lock .title { color: {{Color("accent")}}; font-size: 28px; font-weight: 600; }
            .sesway-lock .error { color: {{Color("error")}}; }
            .sesway-lock button.suggested-action { background: {{Color("button.primary.bg")}}; color: {{Color("button.primary.text")}}; }
            """);
        Gtk.StyleContext.AddProviderForDisplay(Gdk.Display.GetDefault()!,css,Gtk.Constants.STYLE_PROVIDER_PRIORITY_APPLICATION);
    }

    private static WebKit.NetworkSession? session;
    private static bool schemeRegistered;

    private WebKit.WebView CreateView(WebKit.WebView? related)
    {
        if (session == null)
        {
            session = WebKit.NetworkSession.New(LinuxFolders.Private(Path.Combine(Local,"web")),
                LinuxFolders.Private(Path.Combine(Local,"web-cache")));
            session.OnDownloadStarted += (_,args) => args.Download.Cancel();
        }
        var content = WebKit.UserContentManager.New();
        WebKit.WebView web;
        if (related == null)
        {
            web = WebKit.WebView.NewWithProperties([new GObject.ConstructArgument("network-session",new GObject.Value(session)),
                new GObject.ConstructArgument("user-content-manager",new GObject.Value(content))]);
            content.AddScript(WebKit.UserScript.New(Bridge,WebKit.UserContentInjectedFrames.TopFrame,
                WebKit.UserScriptInjectionTime.Start,[Origin + "*"],null));
            content.OnScriptMessageReceived += (_,args) =>
            {
                // Only the main page, never the detached terminal window or a frame.
                if (exiting || web.GetUri() != Address) return;
                if (!args.Value.IsString()) return;
                var raw = args.Value.ToString();
                Post(() => Dispatch(raw));
            };
            content.RegisterScriptMessageHandler("sesway",null);
        }
        else
        {
            // The detached terminal shares the page's process and origin so the page can move the
            // terminal into it, as with window.open on Windows. It gets no message bridge.
            web = WebKit.WebView.NewWithProperties([new GObject.ConstructArgument("related-view",new GObject.Value(related)),
                new GObject.ConstructArgument("user-content-manager",new GObject.Value(content))]);
        }
        var context = web.GetContext();
        if (!schemeRegistered)
        {
            schemeRegistered = true;
            var security = context.GetSecurityManager();
            security.RegisterUriSchemeAsSecure(Scheme);
            security.RegisterUriSchemeAsCorsEnabled(Scheme);
            context.RegisterUriScheme(Scheme,Serve);
        }
        var settings = web.GetSettings();
        settings.EnableDeveloperExtras = false;
        settings.EnableBackForwardNavigationGestures = false;
        settings.JavascriptCanAccessClipboard = false;
        settings.EnableMediaStream = false;
        settings.EnableWebrtc = false;
        settings.EnableEncryptedMedia = false;
        settings.AllowFileAccessFromFileUrls = false;
        settings.AllowUniversalAccessFromFileUrls = false;
        settings.EnableSpatialNavigation = false;
        settings.JavascriptCanOpenWindowsAutomatically = related == null;
        settings.DefaultCharset = "utf-8";
#if LINUX_SMOKE
        settings.EnableWriteConsoleMessagesToStdout = true;
#endif
        Gdk.RGBA background = new();
        background.Parse(palette.GetProperty(store.Current.Theme).GetProperty("surface.1").GetString()!);
        web.SetBackgroundColor(background);
        web.OnContextMenu += (_,_) => true;
        web.OnPermissionRequest += (_,args) => { args.Request.Deny(); return true; };
        web.OnScriptDialog += (_,_) => true;
        web.OnDecidePolicy += (_,args) =>
        {
            if (args.DecisionType == WebKit.PolicyDecisionType.Response)
            {
                args.Decision.Use();
                return true;
            }
            var action = ((WebKit.NavigationPolicyDecision)args.Decision).GetNavigationAction();
            var uri = action.GetRequest().GetUri();
            var allowed = args.DecisionType == WebKit.PolicyDecisionType.NewWindowAction
                ? uri == Terminal && related == null
                : related == null ? uri == Address && !loaded : uri == Terminal;
            if (allowed && related == null && args.DecisionType == WebKit.PolicyDecisionType.NavigationAction) loaded = true;
            if (allowed) args.Decision.Use();
            else args.Decision.Ignore();
            return true;
        };
        if (related == null)
        {
            web.OnCreate += (_,args) => OpenTerminalWindow(args.NavigationAction);
            AcceptDrop(web);
        }
        return web;
    }

    // Exposes window.chrome.webview, the WebView2 bridge the interface was written for.
    private const string Bridge = """
        (() => {
          'use strict';
          const handler = window.webkit.messageHandlers.sesway;
          const target = new EventTarget();
          const webview = Object.freeze({
            postMessage(data) { handler.postMessage(JSON.stringify(data)); },
            // Dropped files carry no path in WebKit. GTK receives the real drop (see Host.AcceptDrop)
            // and the page only says where it landed; the host pairs the two.
            postMessageWithAdditionalObjects(data, files) {
              if (files?.length) handler.postMessage(JSON.stringify({ op: 'nativeDrop', data }));
            },
            addEventListener(type, listener, options) { target.addEventListener(type, listener, options); },
            removeEventListener(type, listener, options) { target.removeEventListener(type, listener, options); }
          });
          Object.defineProperty(window, 'chrome', { value: Object.freeze({ webview }) });
          Object.defineProperty(window, '__seswayDropAt', { value: (x, y, names) => {
            const target = document.elementFromPoint(x, y);
            if (!target) return;
            const transfer = new DataTransfer();
            for (const name of names) transfer.items.add(new File([], name));
            target.dispatchEvent(new DragEvent('drop', { bubbles: true, cancelable: true, dataTransfer: transfer }));
          } });
          Object.defineProperty(window, '__seswayReceive', { value: data => target.dispatchEvent(new MessageEvent('message', { data })) });
          // The title bar is part of the page: dragging it moves the window, a double click maximizes.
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
    private static void Serve(WebKit.URISchemeRequest request)
    {
        try
        {
            var uri = new Uri(request.GetUri());
            if (request.GetHttpMethod() is not (null or "GET") || uri.Host != "app") throw new UnauthorizedAccessException();
            var relative = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/');
            var full = Path.GetFullPath(Path.Combine(Assets,relative));
            if (!full.StartsWith(Assets + Path.DirectorySeparatorChar,StringComparison.Ordinal) || !File.Exists(full)
                || !Types.TryGetValue(Path.GetExtension(full),out var type))
                throw new FileNotFoundException();
            var bytes = File.ReadAllBytes(full);
            using var data = GLib.Bytes.New(bytes);
            using var stream = Gio.MemoryInputStream.NewFromBytes(data);
            var response = WebKit.URISchemeResponse.New(stream,bytes.Length);
            response.SetContentType(type);
            response.SetStatus(200,null);
            request.FinishWithResponse(response);
        }
        catch (Exception)
        {
            request.FinishError(GLib.Error.NewLiteral(GLib.Functions.QuarkFromString("sesway"),404,"Not found"));
        }
    }

    private Gtk.Window? terminalWindow;
    private Gtk.Widget OpenTerminalWindow(WebKit.NavigationAction action)
    {
        if (terminalWindow != null || lockScreen.IsLocked || exiting || action.GetRequest().GetUri() != Terminal) return null!;
        var browser = CreateView(view);
        var child = Gtk.Window.New();
        child.SetTitle("Sesway");
        child.SetTransientFor(window);
        child.SetDefaultSize(900,600);
        child.SetChild(browser);
        terminalWindow = child;
        void Close() => child.Close();
        lockScreen.Locking += Close;
        browser.OnReadyToShow += (_,_) => child.Present();
        browser.OnClose += (_,_) => child.Close();
        browser.OnNotify += (_,args) =>
        {
            if (args.Pspec.GetName() == "title" && browser.GetTitle() is { } title) child.SetTitle(title);
        };
        child.OnCloseRequest += (_,_) =>
        {
            terminalWindow = null;
            lockScreen.Locking -= Close;
            if (!exiting && !lockScreen.IsLocked) Send(new { kind = "dock" });
            return false;
        };
        return browser;
    }

    public void Send(object message)
    {
        var json = JsonSerializer.Serialize(message,Store.Json);
        Post(() =>
        {
            if (!exiting) _ = view.EvaluateJavascriptAsync("window.__seswayReceive(" + json + ")");
        });
    }

    private static MainLoopContext? loop;
    private static void Post(Action action)
    {
        loop ??= (MainLoopContext)SynchronizationContext.Current!;
        loop.Post(_ => action(),null);
    }

    private bool maximized;
    private void Dispatch(string raw)
    {
        if (exiting || raw.Length > Controller.MessageLimit) return;
        JsonElement message;
        try { message = JsonSerializer.Deserialize<JsonElement>(raw,Store.Json); }
        catch (JsonException) { return; }
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("op",out var op) || op.ValueKind != JsonValueKind.String) return;
        switch (op.GetString())
        {
            case "fullscreen":
                if (message.GetProperty("enabled").GetBoolean()) window.Fullscreen();
                else window.Unfullscreen();
                break;
            case "minimize": window.Minimize(); break;
            case "maximize":
                maximized = window.IsMaximized();
                if (maximized) window.Unmaximize();
                else window.Maximize();
                break;
            case "windowDrag": BeginMove(); break;
            case "nativeDrop":
                // Only files the user has just dropped on the window, and only once.
                if (dropped is { } drop && Environment.TickCount64 - drop.Time < 5000 && message.TryGetProperty("data",out var data))
                    controller.ReceiveDrop(data.GetRawText(),drop.Paths);
                dropped = null;
                break;
            case "quit": _ = Close(); break;
            default: controller.Receive(message); break;
        }
    }

    private (string[] Paths, long Time)? dropped;
    private void AcceptDrop(WebKit.WebView web)
    {
        var target = Gtk.DropTarget.New(Gdk.FileList.GetGType(),Gdk.DragAction.Copy);
        target.SetPropagationPhase(Gtk.PropagationPhase.Capture);
        target.OnDrop += (sender,args) =>
        {
            if (lockScreen.IsLocked) return false;
            var paths = FileListPaths(args.Value.GetBoxed()).Where(File.Exists).Take(100).ToArray();
            if (paths.Length == 0) return false;
            dropped = (paths,Environment.TickCount64);
            var names = JsonSerializer.Serialize(paths.Select(Path.GetFileName));
            _ = web.EvaluateJavascriptAsync(FormattableString.Invariant($"window.__seswayDropAt({args.X},{args.Y},{names})"));
            return true;
        };
        web.AddController(target);
    }

    [System.Runtime.InteropServices.DllImport("libgtk-4.so.1")] private static extern nint gdk_file_list_get_files(nint list);
    [System.Runtime.InteropServices.DllImport("libgio-2.0.so.0")] private static extern nint g_file_get_path(nint file);
    [System.Runtime.InteropServices.DllImport("libglib-2.0.so.0")] private static extern void g_slist_free(nint list);
    [System.Runtime.InteropServices.DllImport("libglib-2.0.so.0")] private static extern void g_free(nint value);

    private static IEnumerable<string> FileListPaths(nint list)
    {
        if (list == 0) yield break;
        var head = gdk_file_list_get_files(list);
        try
        {
            for (var node = head; node != 0; node = System.Runtime.InteropServices.Marshal.ReadIntPtr(node,nint.Size))
            {
                var file = System.Runtime.InteropServices.Marshal.ReadIntPtr(node);
                var path = g_file_get_path(file);
                if (path == 0) continue;
                try { yield return System.Runtime.InteropServices.Marshal.PtrToStringUTF8(path)!; }
                finally { g_free(path); }
            }
        }
        finally { g_slist_free(head); }
    }

    // The last primary-button press on the window, needed to hand the drag to the compositor.
    private (Gdk.Device Device, double X, double Y, uint Time)? press;
    private void TrackPointer()
    {
        var click = Gtk.GestureClick.New();
        click.SetPropagationPhase(Gtk.PropagationPhase.Capture);
        click.SetButton(1);
        click.OnPressed += (gesture,args) =>
        {
            if (gesture.GetDevice() is { } device) press = (device,args.X,args.Y,gesture.GetCurrentEventTime());
        };
        window.AddController(click);
    }

    private void BeginMove()
    {
        if (press is not { } p || window.GetSurface() is not Gdk.Toplevel toplevel) return;
        window.GetSurfaceTransform(out var dx,out var dy);
        toplevel.BeginMove(p.Device,1,p.X + dx,p.Y + dy,p.Time);
        press = null;
    }

    private async Task Close()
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
        if (window == null) application.Release();
        exiting = true;
        instance?.Dispose();
        terminalWindow?.Destroy();
        window?.Destroy();
        application.Quit();
    }

    // Modal question. Safe to call from any thread; the dialog runs on the main loop.
    public Task<bool> Ask(string heading, string body, string accept, string? cancel)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async () =>
        {
            try
            {
                var dialog = Gtk.AlertDialog.NewWithProperties([]);
                dialog.SetMessage(heading);
                dialog.SetDetail(body);
                dialog.SetButtons(cancel == null ? [accept] : [cancel,accept]);
                dialog.SetCancelButton(0);
                dialog.SetDefaultButton(cancel == null ? 0 : 1);
                dialog.SetModal(true);
                var chosen = await dialog.ChooseAsync(window);
                result.TrySetResult(cancel == null || chosen == 1);
            }
            catch (Exception) { result.TrySetResult(false); }
        });
        return result.Task;
    }

    // Passphrase prompt for OpenSSH tools. Returns null when the user cancels.
    public Task<string?> Secret(string prompt)
    {
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            var dialog = Gtk.Window.New();
            dialog.SetTitle("Sesway");
            dialog.SetTransientFor(window);
            dialog.SetModal(true);
            dialog.SetResizable(false);
            dialog.SetDefaultSize(420,-1);
            var label = Gtk.Label.New(prompt);
            label.SetWrap(true);
            label.SetXalign(0);
            var entry = Gtk.PasswordEntry.New();
            entry.SetShowPeekIcon(true);
            var cancel = Gtk.Button.NewWithLabel(Text("cancel"));
            var accept = Gtk.Button.NewWithLabel("OK");
            accept.AddCssClass("suggested-action");
            var buttons = Gtk.Box.New(Gtk.Orientation.Horizontal,8);
            buttons.SetHalign(Gtk.Align.End);
            buttons.Append(cancel);
            buttons.Append(accept);
            var panel = Gtk.Box.New(Gtk.Orientation.Vertical,12);
            foreach (var side in new Action<int>[] { panel.SetMarginTop,panel.SetMarginBottom,panel.SetMarginStart,panel.SetMarginEnd }) side(18);
            panel.Append(label);
            panel.Append(entry);
            panel.Append(buttons);
            dialog.SetChild(panel);
            void Finish(string? value)
            {
                if (result.TrySetResult(value)) dialog.Destroy();
            }
            accept.OnClicked += (_,_) => Finish(entry.GetText());
            entry.OnActivate += (_,_) => Finish(entry.GetText());
            cancel.OnClicked += (_,_) => Finish(null);
            dialog.OnCloseRequest += (_,_) => { result.TrySetResult(null); return false; };
            lockScreen.Locking += () => Finish(null);
            dialog.Present();
            entry.GrabFocus();
        });
        return result.Task;
    }

    private async Task Stop(string code)
    {
        await Ask(Text("startupTitle"),Text(code),Text("close"),null);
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
            using var input = File.OpenRead(Path.Combine(AppContext.BaseDirectory,line[65..]));
            if (!Convert.ToHexString(SHA256.HashData(input)).Equals(line[..64],StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            files++;
        }
        if (files == 0) throw new InvalidDataException();
    }
}
