using Sesway.Core;

namespace Sesway.Linux;

// Master password lock, the counterpart of AppLock on Windows. While locked the web view is
// taken off screen (not just covered), the password safe key is dropped and port forwards stop.
// Idle time counts input in Sesway's own windows; Linux has no portable system-wide idle API.
internal sealed class LockScreen
{
    private readonly Gtk.Stack stack;
    private readonly WebKit.WebView browser;
    private readonly PasswordSafe safe;
    private readonly Store store;
    private readonly Func<string,string> translate;
    private readonly Gtk.PasswordEntry field;
    private readonly Gtk.Button submit;
    private readonly Gtk.Label error;
    private long lastInput = Environment.TickCount64;
    private int generation;
    public bool IsLocked { get; private set; }
    public event Action? Locking;

    public LockScreen(Gtk.Stack stack, WebKit.WebView browser, PasswordSafe safe, Store store, Func<string,string> translate, Gtk.Window window)
    {
        this.stack = stack;
        this.browser = browser;
        this.safe = safe;
        this.store = store;
        this.translate = translate;
        var title = Gtk.Label.New("Sesway");
        title.AddCssClass("title");
        title.SetXalign(0);
        var prompt = Gtk.Label.New(translate("master"));
        prompt.SetXalign(0);
        prompt.SetMarginTop(20);
        field = Gtk.PasswordEntry.New();
        field.SetShowPeekIcon(false);
        field.SetMarginTop(6);
        field.SetProperty("activates-default",new GObject.Value(true));
        submit = Gtk.Button.NewWithLabel(translate("unlock"));
        submit.AddCssClass("suggested-action");
        submit.SetMarginTop(12);
        error = Gtk.Label.New("");
        error.AddCssClass("error");
        error.SetWrap(true);
        error.SetXalign(0);
        error.SetMarginTop(8);
        var panel = Gtk.Box.New(Gtk.Orientation.Vertical,0);
        panel.SetSizeRequest(280,-1);
        panel.SetHalign(Gtk.Align.Center);
        panel.SetValign(Gtk.Align.Center);
        panel.SetHexpand(true);
        panel.SetVexpand(true);
        foreach (var item in new Gtk.Widget[] { title,prompt,field,submit,error }) panel.Append(item);
        var close = Gtk.Button.NewWithLabel(translate("close"));
        close.SetHalign(Gtk.Align.End);
        close.SetValign(Gtk.Align.Start);
        close.SetMarginTop(12);
        close.SetMarginEnd(12);
        close.OnClicked += (_,_) => window.Close();
        var overlay = Gtk.Overlay.New();
        overlay.AddCssClass("sesway-lock");
        overlay.SetChild(panel);
        overlay.AddOverlay(close);
        stack.AddNamed(overlay,"lock");
        submit.OnClicked += async (_,_) => await Unlock();
        field.OnActivate += async (_,_) => await Unlock();

        var keys = Gtk.EventControllerKey.New();
        keys.SetPropagationPhase(Gtk.PropagationPhase.Capture);
        keys.OnKeyPressed += (_,_) => { lastInput = Environment.TickCount64; return false; };
        var motion = Gtk.EventControllerMotion.New();
        motion.OnMotion += (_,_) => lastInput = Environment.TickCount64;
        window.AddController(keys);
        window.AddController(motion);
    }

    public void Start() =>
        GLib.Functions.TimeoutAddSeconds(GLib.Constants.PRIORITY_DEFAULT,5,() =>
        {
            if (store.Current.LockMinutes > 0 && !IsLocked &&
                Environment.TickCount64 - lastInput >= store.Current.LockMinutes * 60000L) Lock();
            return true;
        });

    public void Lock()
    {
        generation++;
        if (IsLocked || !safe.Configured) return;
        IsLocked = true;
        safe.Dispose();
        Locking?.Invoke();
        browser.SetVisible(false);
        stack.SetVisibleChildName("lock");
        error.SetText("");
        field.SetText("");
        field.SetSensitive(true);
        submit.SetSensitive(true);
        field.GrabFocus();
    }

    private async Task Unlock()
    {
        if (!submit.GetSensitive()) return;
        submit.SetSensitive(false);
        field.SetSensitive(false);
        error.SetText(translate("busy"));
        var attempt = generation;
        var value = field.GetText();
        field.SetText("");
        try
        {
            await Task.Run(() => safe.Unlock(value));
            if (attempt != generation)
            {
                safe.Dispose();
                error.SetText("");
                field.SetSensitive(true);
                submit.SetSensitive(true);
                return;
            }
            IsLocked = false;
            browser.SetVisible(true);
            stack.SetVisibleChildName("web");
            browser.GrabFocus();
            lastInput = Environment.TickCount64;
        }
        catch
        {
            error.SetText(translate("wrongMaster"));
            await Task.Delay(750);
            field.SetSensitive(true);
            submit.SetSensitive(true);
            field.GrabFocus();
        }
    }
}
