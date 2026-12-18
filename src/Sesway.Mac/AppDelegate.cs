using AppKit;
using Foundation;
using ObjCRuntime;

namespace Sesway.Mac;

// Application life cycle and the menu bar. Without an Edit menu WKWebView would not get
// ⌘C, ⌘V, ⌘X, ⌘A and ⌘Z, so the standard items are wired to the responder chain.
internal sealed class AppDelegate : NSApplicationDelegate
{
    private readonly Host host = new();

    public override void DidFinishLaunching(NSNotification notification)
    {
        NSApplication.SharedApplication.MainMenu = Menu("en");
        Host.Activate();
        host.Start();
    }

    // Quitting goes through the same confirmation as closing the window.
    public override NSApplicationTerminateReply ApplicationShouldTerminate(NSApplication sender)
    {
        if (host.Exiting) return NSApplicationTerminateReply.Now;
        _ = host.Close();
        return NSApplicationTerminateReply.Cancel;
    }

    public override bool ApplicationShouldTerminateAfterLastWindowClosed(NSApplication sender) => false;

    // Clicking the Dock icon brings the window back.
    public override bool ApplicationShouldHandleReopen(NSApplication sender, bool hasVisibleWindows)
    {
        host.Present();
        return true;
    }

    // Called once the workspace language is known, and again when it changes.
    public static void Translate(string language) => NSApplication.SharedApplication.MainMenu = Menu(language);

    private static NSMenuItem Item(string title, string action, string key, NSEventModifierMask? mask = null)
    {
        var item = new NSMenuItem(title,new Selector(action),key);
        if (mask is { } modifiers) item.KeyEquivalentModifierMask = modifiers;
        return item;
    }

    private static NSMenuItem Submenu(string title, params NSMenuItem[] items)
    {
        var menu = new NSMenu(title);
        foreach (var item in items) menu.AddItem(item);
        return new NSMenuItem(title) { Submenu = menu };
    }

    private static NSMenu Menu(string language)
    {
        string T(string key) => Texts.Get(key,language);
        var bar = new NSMenu();
        bar.AddItem(Submenu("Sesway",
            Item(T("about"),"orderFrontStandardAboutPanel:",""),
            NSMenuItem.SeparatorItem,
            Item(T("hide"),"hide:","h"),
            Item(T("hideOthers"),"hideOtherApplications:","h",NSEventModifierMask.CommandKeyMask | NSEventModifierMask.AlternateKeyMask),
            Item(T("showAll"),"unhideAllApplications:",""),
            NSMenuItem.SeparatorItem,
            Item(T("quit"),"terminate:","q")));
        bar.AddItem(Submenu(T("edit"),
            Item(T("undo"),"undo:","z"),
            Item(T("redo"),"redo:","Z"),
            NSMenuItem.SeparatorItem,
            Item(T("cut"),"cut:","x"),
            Item(T("copy"),"copy:","c"),
            Item(T("paste"),"paste:","v"),
            Item(T("selectAll"),"selectAll:","a")));
        bar.AddItem(Submenu(T("view"),
            Item(T("fullScreen"),"toggleFullScreen:","f",NSEventModifierMask.CommandKeyMask | NSEventModifierMask.ControlKeyMask)));
        var window = Submenu(T("window"),
            Item(T("minimize"),"performMiniaturize:","m"),
            Item(T("zoom"),"performZoom:",""));
        bar.AddItem(window);
        NSApplication.SharedApplication.WindowsMenu = window.Submenu!;
        return bar;
    }
}
