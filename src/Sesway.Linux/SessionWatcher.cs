using System.Runtime.InteropServices;

namespace Sesway.Linux;

// Locks Sesway together with the desktop, like SessionSwitch on Windows: when the screen saver
// or lock screen turns on, when logind asks the session to lock, and before the system sleeps.
// Every bus is optional; a missing one only means that trigger is not available.
// The subscription goes through GIO directly: GirCore 0.8.1 cannot marshal the signal callback.
internal static class SessionWatcher
{
    private const string Gio = "libgio-2.0.so.0", GLib = "libglib-2.0.so.0";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SignalCallback(IntPtr connection, IntPtr sender, IntPtr path, IntPtr iface, IntPtr signal, IntPtr parameters, IntPtr data);

    [DllImport(Gio)] private static extern IntPtr g_bus_get_sync(int type, IntPtr cancellable, out IntPtr error);
    [DllImport(Gio)] private static extern uint g_dbus_connection_signal_subscribe(IntPtr connection, string? sender, string? iface, string? member,
        string? path, string? arg0, int flags, IntPtr callback, IntPtr data, IntPtr free);
    [DllImport(Gio)] private static extern IntPtr g_dbus_connection_call_sync(IntPtr connection, string name, string path, string iface, string method,
        IntPtr parameters, IntPtr replyType, int flags, int timeout, IntPtr cancellable, out IntPtr error);
    [DllImport(GLib)] private static extern IntPtr g_variant_new_tuple(IntPtr[] children, nuint count);
    [DllImport(GLib)] private static extern IntPtr g_variant_new_uint32(uint value);
    [DllImport(GLib)] private static extern IntPtr g_variant_get_type_string(IntPtr value);
    [DllImport(GLib)] private static extern IntPtr g_variant_get_child_value(IntPtr value, nuint index);
    [DllImport(GLib)] private static extern bool g_variant_get_boolean(IntPtr value);
    [DllImport(GLib)] private static extern IntPtr g_variant_get_string(IntPtr value, IntPtr length);
    [DllImport(GLib)] private static extern void g_variant_unref(IntPtr value);
    [DllImport(GLib)] private static extern void g_error_free(IntPtr error);

    // Kept for the life of the process: GIO holds the function pointers.
    private static SignalCallback? onLock, onActive;
    private static Action lockNow = () => { };

    public static void Start(Action action)
    {
        lockNow = action;
        onLock = (_,_,_,_,_,_,_) => Locked();
        onActive = (_,_,_,_,_,parameters,_) => { if (Active(parameters)) Locked(); };
        var active = Marshal.GetFunctionPointerForDelegate(onActive);
        var locked = Marshal.GetFunctionPointerForDelegate(onLock);
        try
        {
            var session = Bus(2);
            if (session != IntPtr.Zero)
                // Any sender: the owner of these names differs between desktops, and a false signal can
                // only lock Sesway, never unlock it.
                foreach (var name in new[] { "org.freedesktop.ScreenSaver","org.gnome.ScreenSaver","org.mate.ScreenSaver","org.cinnamon.ScreenSaver" })
                    g_dbus_connection_signal_subscribe(session,null,name,"ActiveChanged",null,null,0,active,IntPtr.Zero,IntPtr.Zero);
            var system = Bus(1);
            if (system != IntPtr.Zero)
            {
                // Without our own session path, any "lock" from logind locks Sesway: safe, never weaker.
                g_dbus_connection_signal_subscribe(system,"org.freedesktop.login1","org.freedesktop.login1.Session","Lock",
                    SessionPath(system),null,0,locked,IntPtr.Zero,IntPtr.Zero);
                g_dbus_connection_signal_subscribe(system,"org.freedesktop.login1","org.freedesktop.login1.Manager","PrepareForSleep",
                    "/org/freedesktop/login1",null,0,active,IntPtr.Zero,IntPtr.Zero);
            }
        }
        catch (DllNotFoundException error) { Host.Trace("session watch: " + error.Message); }
    }

    // GBusType: 1 = system, 2 = session.
    private static IntPtr Bus(int type)
    {
        var bus = g_bus_get_sync(type,IntPtr.Zero,out var error);
        if (error != IntPtr.Zero) { Host.Trace((type == 2 ? "session" : "system") + " bus unavailable"); g_error_free(error); }
        return bus;
    }

    private static string? SessionPath(IntPtr system)
    {
        var arguments = g_variant_new_tuple([g_variant_new_uint32((uint)Environment.ProcessId)],1);
        var reply = g_dbus_connection_call_sync(system,"org.freedesktop.login1","/org/freedesktop/login1","org.freedesktop.login1.Manager",
            "GetSessionByPID",arguments,IntPtr.Zero,0,2000,IntPtr.Zero,out var error);
        if (error != IntPtr.Zero) { g_error_free(error); return null; }
        var child = g_variant_get_child_value(reply,0);
        var path = Marshal.PtrToStringUTF8(g_variant_get_string(child,IntPtr.Zero));
        g_variant_unref(child);
        g_variant_unref(reply);
        return path;
    }

    private static bool Active(IntPtr parameters)
    {
        if (Marshal.PtrToStringUTF8(g_variant_get_type_string(parameters)) != "(b)") return false;
        var child = g_variant_get_child_value(parameters,0);
        var value = g_variant_get_boolean(child);
        g_variant_unref(child);
        return value;
    }

    // Signals arrive on the main context already; the lock still runs from idle so the callback returns at once.
    private static void Locked() => global::GLib.Functions.IdleAdd(global::GLib.Constants.PRIORITY_DEFAULT,() =>
    {
        // An exception must never unwind into GLib: it would end the process.
        try { lockNow(); }
        catch (Exception error) { Host.Trace("lock: " + error); }
        return false;
    });
}
