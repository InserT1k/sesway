using AppKit;
using CoreGraphics;
using Foundation;
using Sesway.Core;

namespace Sesway.Mac;

// Master password lock, the counterpart of AppLock on Windows. While locked the web view is
// taken out of the window (not just covered), the password safe key is dropped and port
// forwards stop. Sesway also locks when the Mac locks its screen, sleeps or switches user,
// and after the idle time measured across the whole system, as on Windows.
internal sealed class LockScreen
{
    private readonly Host host;
    private readonly PasswordSafe safe;
    private readonly Store store;
    private readonly NSView panel;
    private readonly NSTextField title, prompt, error;
    private readonly NSSecureTextField field;
    private readonly NSButton submit;
    private int generation;
    private NSTimer? timer;
    public bool IsLocked { get; private set; }
    public event Action? Locking;

    public LockScreen(Host host, PasswordSafe safe, Store store)
    {
        this.host = host;
        this.safe = safe;
        this.store = store;
        title = NSTextField.CreateLabel("Sesway");
        title.Font = NSFont.SystemFontOfSize(28,NSFontWeight.Semibold)!;
        prompt = NSTextField.CreateLabel(host.Text("master"));
        field = new NSSecureTextField { PlaceholderString = host.Text("master") };
        field.WidthAnchor.ConstraintEqualTo(280).Active = true;
        submit = NSButton.CreateButton(host.Text("unlock"),Unlock);
        submit.KeyEquivalent = "\r";
        error = NSTextField.CreateWrappingLabel("");
        error.PreferredMaxLayoutWidth = 280;
        var stack = NSStackView.FromViews([title,prompt,field,submit,error]);
        stack.Orientation = NSUserInterfaceLayoutOrientation.Vertical;
        stack.Alignment = NSLayoutAttribute.Leading;
        stack.Spacing = 8;
        stack.SetCustomSpacing(20,title);
        stack.TranslatesAutoresizingMaskIntoConstraints = false;
        panel = new NSView { WantsLayer = true };
        panel.AddSubview(stack);
        stack.CenterXAnchor.ConstraintEqualTo(panel.CenterXAnchor).Active = true;
        stack.CenterYAnchor.ConstraintEqualTo(panel.CenterYAnchor).Active = true;
        field.Activated += (_,_) => Unlock();
    }

    public void ApplyTheme()
    {
        if (panel.Layer is { } layer) layer.BackgroundColor = host.Color("surface.1").CGColor;
        title.TextColor = host.Color("accent");
        prompt.TextColor = host.Color("text.primary");
        error.TextColor = host.Color("error");
        submit.BezelColor = host.Color("button.primary.bg");
    }

    public void Start()
    {
        timer = NSTimer.CreateRepeatingScheduledTimer(5,_ =>
        {
            if (store.Current.LockMinutes <= 0 || IsLocked) return;
            // Seconds since the last keyboard, mouse or trackpad input anywhere on this Mac.
            var idle = CGEventSource.GetSecondsSinceLastEventType(CGEventSourceStateID.HidSystem,unchecked((CGEventType)(~0)));
            if (idle >= store.Current.LockMinutes * 60) Lock();
        });
        void OnSystem(NSNotification _) => NSApplication.SharedApplication.BeginInvokeOnMainThread(Lock);
        NSDistributedNotificationCenter.DefaultCenter.AddObserver(new NSString("com.apple.screenIsLocked"),OnSystem);
        var workspace = NSWorkspace.SharedWorkspace.NotificationCenter;
        workspace.AddObserver(NSWorkspace.WillSleepNotification,OnSystem);
        workspace.AddObserver(NSWorkspace.SessionDidResignActiveNotification,OnSystem);
    }

    public void Lock()
    {
        generation++;
        if (IsLocked || !safe.Configured || host.Window is not { } window) return;
        IsLocked = true;
        safe.Dispose();
        Locking?.Invoke();
        // Close any sheet (passphrase prompt, question) that belongs to the unlocked state.
        while (window.AttachedSheet is { } sheet) window.EndSheet(sheet,NSModalResponse.Cancel);
        ApplyTheme();
        window.ContentView = panel;
        error.StringValue = "";
        field.StringValue = "";
        field.Enabled = true;
        submit.Enabled = true;
        window.MakeFirstResponder(field);
        host.PlaceTrafficLights();
    }

    private async void Unlock()
    {
        if (!submit.Enabled) return;
        submit.Enabled = false;
        field.Enabled = false;
        error.StringValue = host.Text("busy");
        var attempt = generation;
        var value = field.StringValue;
        field.StringValue = "";
        try
        {
            await Task.Run(() => safe.Unlock(value));
            if (attempt != generation)
            {
                safe.Dispose();
                error.StringValue = "";
                field.Enabled = true;
                submit.Enabled = true;
                return;
            }
            IsLocked = false;
            if (host.Window is { } window)
            {
                window.ContentView = host.View;
                window.MakeFirstResponder(host.View);
                host.PlaceTrafficLights();
            }
        }
        catch
        {
            error.StringValue = host.Text("wrongMaster");
            await Task.Delay(750);
            field.Enabled = true;
            submit.Enabled = true;
            host.Window?.MakeFirstResponder(field);
        }
    }
}
