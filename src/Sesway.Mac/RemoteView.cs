using AppKit;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using ObjCRuntime;
using Sesway.Remote;

namespace Sesway.Mac;

// The remote desktop of one RDP tab: a layer-backed view laid over the web view at the rectangle
// the page reserves for it (the counterpart of the mstsc window on Windows and RdpView on Linux).
// Pointer, wheel and keyboard input go to the server while the view is first responder.
// Command is sent as Ctrl, so Cmd+C and Cmd+V copy and paste on the server as Mac users expect;
// Win and the other combinations are in the page's key menu.
[Register("SeswayRemoteView")]
internal sealed class RemoteView : NSView
{
    private readonly RemoteDesktop desktop;
    private readonly bool follow;
    private byte[] pixels = [];
    private long seen = -1;
    private int queued;
    private bool closed;
    private (int Width,int Height) wanted;
    private NSTimer? resizeTimer;
    private NSTrackingArea? tracking;

    public RemoteView(RemoteDesktop desktop, bool follow) : base(CGRect.Empty)
    {
        this.desktop = desktop;
        this.follow = follow;
        WantsLayer = true;
        Layer!.BackgroundColor = NSColor.Black.CGColor;
        Layer.ContentsGravity = CALayer.GravityResizeAspect;
        Hidden = true;
        desktop.Changed += Queue;
        Queue();
    }

    private RemoteView(NativeHandle handle) : base(handle) { desktop = null!; }

    public override bool IsFlipped => true;
    public override bool AcceptsFirstResponder() => true;
    public override bool AcceptsFirstMouse(NSEvent? theEvent) => true;
    public int Painted { get; private set; }

    // Rectangle in page points, measured from the top left of the web view.
    public void Place(NSView parent, int x, int y, int width, int height, bool covered)
    {
        if (closed) return;
        if (Superview != parent)
        {
            RemoveFromSuperview();
            parent.AddSubview(this,NSWindowOrderingMode.Above,null);
        }
        var show = width > 0 && height > 0 && !covered;
        if (show)
        {
            var top = parent.IsFlipped ? y : parent.Bounds.Height - y - height;
            Frame = new CGRect(x,top,width,height);
            if (follow && (width,height) != wanted)
            {
                wanted = (width,height);
                // Resize once the tab has settled, not on every step of a window drag.
                resizeTimer?.Invalidate();
                resizeTimer = NSTimer.CreateScheduledTimer(0.4,false,_ =>
                {
                    if (!closed && (desktop.Width,desktop.Height) != (wanted.Width & ~1,wanted.Height)) desktop.Resize(wanted.Width,wanted.Height);
                });
            }
        }
        if (Hidden == !show) return;
        Hidden = !show;
        if (show) Window?.MakeFirstResponder(this);
        else
        {
            desktop.ReleaseAll();
            if (Window?.FirstResponder == this) Window.MakeFirstResponder(parent);
        }
    }

    private void Queue()
    {
        if (Interlocked.Exchange(ref queued,1) == 1) return;
        BeginInvokeOnMainThread(() =>
        {
            Interlocked.Exchange(ref queued,0);
            Paint();
        });
    }

    private void Paint()
    {
        if (closed || !desktop.CopyTo(ref pixels,ref seen,out var width,out var height)) return;
        using var data = NSData.FromArray(pixels);
        using var provider = new CGDataProvider(data);
        using var space = CGColorSpace.CreateSrgb();
        var image = new CGImage(width,height,8,32,width * 4,space,CGBitmapFlags.ByteOrderDefault | CGBitmapFlags.NoneSkipLast,
            provider,null,false,CGColorRenderingIntent.Default);
        Layer!.Contents = image;
        Painted++;
    }

    public override void UpdateTrackingAreas()
    {
        if (tracking != null) RemoveTrackingArea(tracking);
        tracking = new NSTrackingArea(Bounds,NSTrackingAreaOptions.MouseMoved | NSTrackingAreaOptions.ActiveInKeyWindow
            | NSTrackingAreaOptions.InVisibleRect | NSTrackingAreaOptions.CursorUpdate,this,null);
        AddTrackingArea(tracking);
        base.UpdateTrackingAreas();
    }

    // The server's pointer is drawn into the image.
    public override void CursorUpdate(NSEvent theEvent) => NSCursor.Hide();
    public override void MouseExited(NSEvent theEvent) => NSCursor.Unhide();

    private void Move(NSEvent e)
    {
        var point = ConvertPointFromView(e.LocationInWindow,null);
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 0 || height <= 0 || desktop.Width <= 0 || desktop.Height <= 0) return;
        var scale = Math.Min(width / desktop.Width,height / desktop.Height);
        var left = (width - desktop.Width * scale) / 2;
        var top = (height - desktop.Height * scale) / 2;
        desktop.MouseMove((int)Math.Round((point.X - left) / scale),(int)Math.Round((point.Y - top) / scale));
    }

    private void Button(NSEvent e, int button, bool pressed)
    {
        if (pressed) Window?.MakeFirstResponder(this);
        Move(e);
        desktop.MouseButton(button,pressed);
    }

    public override void MouseMoved(NSEvent theEvent) => Move(theEvent);
    public override void MouseDragged(NSEvent theEvent) => Move(theEvent);
    public override void RightMouseDragged(NSEvent theEvent) => Move(theEvent);
    public override void OtherMouseDragged(NSEvent theEvent) => Move(theEvent);
    public override void MouseDown(NSEvent theEvent) => Button(theEvent,1,true);
    public override void MouseUp(NSEvent theEvent) => Button(theEvent,1,false);
    public override void RightMouseDown(NSEvent theEvent) => Button(theEvent,3,true);
    public override void RightMouseUp(NSEvent theEvent) => Button(theEvent,3,false);
    // Button numbers 2, 3 and 4 are middle, back and forward.
    public override void OtherMouseDown(NSEvent theEvent) => Button(theEvent,Other(theEvent),true);
    public override void OtherMouseUp(NSEvent theEvent) => Button(theEvent,Other(theEvent),false);
    private static int Other(NSEvent e) => e.ButtonNumber switch { 2 => 2, 3 => 8, 4 => 9, _ => 0 };

    private double wheel;
    public override void ScrollWheel(NSEvent theEvent)
    {
        Move(theEvent);
        // Trackpads report points, wheels report lines; RDP counts 120 per notch, positive away from the user.
        var step = theEvent.HasPreciseScrollingDeltas ? 12.0 : 120.0;
        wheel += theEvent.ScrollingDeltaY * step;
        var units = (int)Math.Truncate(wheel / 30) * 30;
        if (units != 0)
        {
            wheel -= units;
            desktop.Wheel(units,true);
        }
        var sideways = (int)Math.Round(-theEvent.ScrollingDeltaX * step);
        if (sideways != 0) desktop.Wheel(sideways,false);
    }

    public override void KeyDown(NSEvent theEvent) => Key(theEvent.KeyCode,true);
    public override void KeyUp(NSEvent theEvent) => Key(theEvent.KeyCode,false);

    // Command combinations would otherwise go to the menu bar. Cmd+Q, Cmd+W, Cmd+H and Cmd+Tab stay with macOS.
    public override bool PerformKeyEquivalent(NSEvent theEvent)
    {
        if (Window?.FirstResponder != this || Hidden) return base.PerformKeyEquivalent(theEvent);
        if (theEvent.Type != NSEventType.KeyDown) return base.PerformKeyEquivalent(theEvent);
        var letter = theEvent.CharactersIgnoringModifiers?.ToLowerInvariant();
        if ((theEvent.ModifierFlags & NSEventModifierMask.CommandKeyMask) != 0 && letter is "q" or "w" or "h" or "m")
            return base.PerformKeyEquivalent(theEvent);
        // macOS sends no key-up for a key pressed with Command held, so press and release it now.
        Key(theEvent.KeyCode,true);
        Key(theEvent.KeyCode,false);
        return true;
    }

    // Fires once when a modifier key goes down and once when it comes up.
    public override void FlagsChanged(NSEvent theEvent)
    {
        var code = theEvent.KeyCode;
        var mask = MacKeys.Modifier(code);
        if (mask == 0) return;
        if (mask == NSEventModifierMask.AlphaShiftKeyMask)
        {
            // Caps Lock toggles on the server as well: one press and release per change.
            Key(code,true);
            Key(code,false);
            return;
        }
        Key(code,!downModifiers.Contains(code) && (theEvent.ModifierFlags & mask) != 0);
    }

    // Left and right modifier keys share one flag, so the held ones are tracked by key code.
    private readonly HashSet<ushort> downModifiers = [];

    private void Key(ushort code, bool pressed)
    {
        if (MacKeys.Scancode(code) is not { } scancode) return;
        if (MacKeys.Modifier(code) != 0 && MacKeys.Modifier(code) != NSEventModifierMask.AlphaShiftKeyMask)
        {
            if (pressed) downModifiers.Add(code);
            else downModifiers.Remove(code);
        }
        desktop.Key(scancode,pressed);
    }

    public override bool ResignFirstResponder()
    {
        desktop.ReleaseAll();
        downModifiers.Clear();
        NSCursor.Unhide();
        return base.ResignFirstResponder();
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
        if (!Hidden) Window?.MakeFirstResponder(this);
    }

    public void Close()
    {
        if (closed) return;
        closed = true;
        desktop.Changed -= Queue;
        resizeTimer?.Invalidate();
        NSCursor.Unhide();
        RemoveFromSuperview();
    }
}

// macOS virtual key codes (Carbon kVK_*) to PC/AT set 1 scan codes, by key position.
internal static class MacKeys
{
    private static readonly Dictionary<ushort,ushort> map = new()
    {
        [0x00] = 0x1E, [0x01] = 0x1F, [0x02] = 0x20, [0x03] = 0x21, [0x04] = 0x23, [0x05] = 0x22, [0x06] = 0x2C, [0x07] = 0x2D,
        [0x08] = 0x2E, [0x09] = 0x2F, [0x0A] = 0x56, [0x0B] = 0x30, [0x0C] = 0x10, [0x0D] = 0x11, [0x0E] = 0x12, [0x0F] = 0x13,
        [0x10] = 0x15, [0x11] = 0x14, [0x12] = 0x02, [0x13] = 0x03, [0x14] = 0x04, [0x15] = 0x05, [0x16] = 0x07, [0x17] = 0x06,
        [0x18] = 0x0D, [0x19] = 0x0A, [0x1A] = 0x08, [0x1B] = 0x0C, [0x1C] = 0x09, [0x1D] = 0x0B, [0x1E] = 0x1B, [0x1F] = 0x18,
        [0x20] = 0x16, [0x21] = 0x1A, [0x22] = 0x17, [0x23] = 0x19, [0x24] = 0x1C, [0x25] = 0x26, [0x26] = 0x24, [0x27] = 0x28,
        [0x28] = 0x25, [0x29] = 0x27, [0x2A] = 0x2B, [0x2B] = 0x33, [0x2C] = 0x35, [0x2D] = 0x31, [0x2E] = 0x32, [0x2F] = 0x34,
        [0x30] = 0x0F, [0x31] = 0x39, [0x32] = 0x29, [0x33] = 0x0E, [0x35] = 0x01,
        // Command as Ctrl, Option as Alt.
        [0x37] = 0x1D, [0x36] = 0xE01D, [0x38] = 0x2A, [0x3C] = 0x36, [0x39] = 0x3A, [0x3A] = 0x38, [0x3D] = 0xE038,
        [0x3B] = 0x1D, [0x3E] = 0xE01D,
        [0x41] = 0x53, [0x43] = 0x37, [0x45] = 0x4E, [0x47] = 0x45, [0x4B] = 0xE035, [0x4C] = 0xE01C, [0x4E] = 0x4A, [0x51] = 0x59,
        [0x52] = 0x52, [0x53] = 0x4F, [0x54] = 0x50, [0x55] = 0x51, [0x56] = 0x4B, [0x57] = 0x4C, [0x58] = 0x4D, [0x59] = 0x47,
        [0x5B] = 0x48, [0x5C] = 0x49, [0x5D] = 0x7D, [0x5E] = 0x73,
        [0x60] = 0x3F, [0x61] = 0x40, [0x62] = 0x41, [0x63] = 0x3D, [0x64] = 0x42, [0x65] = 0x43, [0x67] = 0x57, [0x69] = 0x64,
        [0x6B] = 0x65, [0x6D] = 0x44, [0x6F] = 0x58, [0x71] = 0x66, [0x72] = 0xE052, [0x73] = 0xE047, [0x74] = 0xE049,
        [0x75] = 0xE053, [0x76] = 0x3E, [0x77] = 0xE04F, [0x78] = 0x3C, [0x79] = 0xE051, [0x7A] = 0x3B, [0x7B] = 0xE04B,
        [0x7C] = 0xE04D, [0x7D] = 0xE050, [0x7E] = 0xE048,
    };

    public static ushort? Scancode(ushort code) => map.TryGetValue(code,out var value) ? value : null;

    public static NSEventModifierMask Modifier(ushort code) => code switch
    {
        0x37 or 0x36 => NSEventModifierMask.CommandKeyMask,
        0x38 or 0x3C => NSEventModifierMask.ShiftKeyMask,
        0x3A or 0x3D => NSEventModifierMask.AlternateKeyMask,
        0x3B or 0x3E => NSEventModifierMask.ControlKeyMask,
        0x39 => NSEventModifierMask.AlphaShiftKeyMask,
        _ => 0
    };
}
