using Sesway.Remote;

namespace Sesway.Linux;

// The remote desktop of one RDP tab: a GTK picture laid over the web view at the rectangle the
// page reserves for it (the counterpart of the mstsc window on Windows). Pointer, wheel and
// keyboard input go to the server while the picture has focus. The server's pointer is drawn
// into the image, so the local pointer is hidden over it.
internal sealed class RdpView : IDisposable
{
    private readonly Gtk.Overlay layer;
    private readonly Gtk.ScrolledWindow frame;
    private readonly Gtk.Picture picture;
    private readonly RemoteDesktop desktop;
    private readonly bool follow;
    private byte[] pixels = [];
    private long seen = -1;
    private int queued;
    private bool closed;
    private (int Width,int Height) wanted;
    private uint resizeTimer;

    // follow: the remote desktop follows the size of the tab ("full screen" profiles).
    public RdpView(Gtk.Overlay layer, RemoteDesktop desktop, bool follow)
    {
        this.layer = layer;
        this.desktop = desktop;
        this.follow = follow;
        picture = Gtk.Picture.New();
        picture.SetCanShrink(true);
        picture.SetContentFit(Gtk.ContentFit.Contain);
        picture.SetFocusable(true);
        picture.SetCanFocus(true);
        picture.SetCursor(Gdk.Cursor.NewFromName("none",null));
        // A scrolled window without scrollbars reports its own size request as its natural size,
        // so the overlay places the picture exactly in the page's rectangle whatever the image size.
        frame = Gtk.ScrolledWindow.New();
        frame.SetPolicy(Gtk.PolicyType.External,Gtk.PolicyType.External);
        frame.SetPropagateNaturalWidth(false);
        frame.SetPropagateNaturalHeight(false);
        frame.SetChild(picture);
        frame.SetHalign(Gtk.Align.Start);
        frame.SetValign(Gtk.Align.Start);
        frame.SetVisible(false);
        frame.AddCssClass("sesway-rdp");
        Input();
        layer.AddOverlay(frame);
        desktop.Changed += Queue;
        Queue();
    }

    public bool Visible => frame.GetVisible();
    public int Painted { get; private set; }
    public (int Width,int Height) Size => (frame.GetWidth(),frame.GetHeight());

    // Rectangle in page pixels; an empty one hides the desktop (another tab, or a menu over it).
    public void Place(int x, int y, int width, int height, bool covered)
    {
        if (closed) return;
        var show = width > 0 && height > 0 && !covered;
        if (show)
        {
            frame.SetMarginStart(x);
            frame.SetMarginTop(y);
            frame.SetSizeRequest(width,height);
            if (follow && (width,height) != wanted)
            {
                wanted = (width,height);
                // Resize once the tab has settled, not on every step of a window drag.
                if (resizeTimer != 0) GLib.Functions.SourceRemove(resizeTimer);
                resizeTimer = GLib.Functions.TimeoutAdd(GLib.Constants.PRIORITY_DEFAULT,400,() =>
                {
                    resizeTimer = 0;
                    if (!closed && (desktop.Width,desktop.Height) != (wanted.Width & ~1,wanted.Height)) desktop.Resize(wanted.Width,wanted.Height);
                    return false;
                });
            }
        }
        if (frame.GetVisible() == show) return;
        frame.SetVisible(show);
        if (show) picture.GrabFocus();
        else desktop.ReleaseAll();
    }

    public void Combination(string keys)
    {
        ushort[] codes = keys switch
        {
            "ctrlAltDel" => [0x1D,0x38,0xE053],
            "ctrlShiftEsc" => [0x1D,0x2A,0x01],
            "win" => [0xE05B],
            "altTab" => [0x38,0x0F],
            "printScreen" => [0xE037],
            _ => throw new InvalidDataException()
        };
        desktop.Press(codes);
        GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_DEFAULT,() => { if (!closed) picture.GrabFocus(); return false; });
    }

    private void Queue()
    {
        // At most one repaint waits on the main loop; a burst of updates draws once.
        if (Interlocked.Exchange(ref queued,1) == 1) return;
        GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_DEFAULT_IDLE,() =>
        {
            Interlocked.Exchange(ref queued,0);
            Paint();
            return false;
        });
    }

    private void Paint()
    {
        if (closed || !desktop.CopyTo(ref pixels,ref seen,out var width,out var height)) return;
        using var bytes = GLib.Bytes.New(pixels);
        var texture = Gdk.MemoryTexture.New(width,height,Gdk.MemoryFormat.R8g8b8a8,bytes,(nuint)(width * 4));
        picture.SetPaintable(texture);
        Painted++;
    }

    // Maps a point in the picture to the remote desktop, which is drawn centred and scaled to fit.
    private (int X,int Y) Remote(double x, double y)
    {
        double width = picture.GetWidth(), height = picture.GetHeight();
        if (width <= 0 || height <= 0 || desktop.Width <= 0 || desktop.Height <= 0) return (0,0);
        var scale = Math.Min(width / desktop.Width,height / desktop.Height);
        var left = (width - desktop.Width * scale) / 2;
        var top = (height - desktop.Height * scale) / 2;
        return ((int)Math.Round((x - left) / scale),(int)Math.Round((y - top) / scale));
    }

    private void Input()
    {
        var motion = Gtk.EventControllerMotion.New();
        motion.OnMotion += (_,args) =>
        {
            var (x,y) = Remote(args.X,args.Y);
            desktop.MouseMove(x,y);
        };
        picture.AddController(motion);

        var click = Gtk.GestureClick.New();
        click.SetButton(0);
        click.OnPressed += (gesture,args) =>
        {
            picture.GrabFocus();
            var (x,y) = Remote(args.X,args.Y);
            desktop.MouseMove(x,y);
            desktop.MouseButton((int)gesture.GetCurrentButton(),true);
        };
        click.OnReleased += (gesture,args) =>
        {
            var (x,y) = Remote(args.X,args.Y);
            desktop.MouseMove(x,y);
            desktop.MouseButton((int)gesture.GetCurrentButton(),false);
        };
        picture.AddController(click);

        var scroll = Gtk.EventControllerScroll.New(Gtk.EventControllerScrollFlags.BothAxes);
        scroll.OnScroll += (_,args) =>
        {
            // GTK reports positive dy downwards; RDP counts 120 per notch, positive upwards.
            if (args.Dy != 0) desktop.Wheel((int)Math.Round(-args.Dy * 120),true);
            if (args.Dx != 0) desktop.Wheel((int)Math.Round(args.Dx * 120),false);
            return true;
        };
        picture.AddController(scroll);

        var keys = Gtk.EventControllerKey.New();
        keys.OnKeyPressed += (_,args) => Key(args.Keycode,true);
        keys.OnKeyReleased += (_,args) => Key(args.Keycode,false);
        picture.AddController(keys);

        var focus = Gtk.EventControllerFocus.New();
        focus.OnLeave += (_,_) => desktop.ReleaseAll();
        picture.AddController(focus);
    }

    private bool Key(uint keycode, bool pressed)
    {
        // GTK reports XKB key codes, which are Linux evdev codes plus 8 on X11 and Wayland alike.
        if (keycode < 8 || Scancodes.FromEvdev(keycode - 8) is not { } scancode) return true;
        desktop.Key(scancode,pressed);
        return true;
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        desktop.Changed -= Queue;
        if (resizeTimer != 0) GLib.Functions.SourceRemove(resizeTimer);
        layer.RemoveOverlay(frame);
    }
}

// Linux input event codes (linux/input-event-codes.h) to PC/AT set 1 scan codes.
internal static class Scancodes
{
    public static ushort? FromEvdev(uint code) => code switch
    {
        // Escape to keypad period: the evdev numbering follows set 1 directly.
        >= 1 and <= 83 => (ushort)code,
        86 => 0x56, 87 => 0x57, 88 => 0x58, 89 => 0x73, 92 => 0x79, 94 => 0x7B,
        96 => 0xE01C, 97 => 0xE01D, 98 => 0xE035, 99 => 0xE037, 100 => 0xE038,
        102 => 0xE047, 103 => 0xE048, 104 => 0xE049, 105 => 0xE04B, 106 => 0xE04D,
        107 => 0xE04F, 108 => 0xE050, 109 => 0xE051, 110 => 0xE052, 111 => 0xE053,
        113 => 0xE020, 114 => 0xE02E, 115 => 0xE030, 117 => 0x59, 121 => 0x7E, 124 => 0x7D,
        125 => 0xE05B, 126 => 0xE05C, 127 => 0xE05D,
        >= 183 and <= 193 => (ushort)(0x64 + code - 183), 194 => 0x76,
        _ => null
    };
}
