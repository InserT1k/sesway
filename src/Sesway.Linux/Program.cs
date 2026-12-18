using Sesway.Linux;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("linux")]

// WebKitGTK's DMA-BUF renderer fails on some virtual machines and older drivers and shows an
// empty window. Users can still opt in by setting the variable themselves.
if (Environment.GetEnvironmentVariable("WEBKIT_DISABLE_DMABUF_RENDERER") == null && Host.InVirtualMachine())
    Environment.SetEnvironmentVariable("WEBKIT_DISABLE_DMABUF_RENDERER","1");

WebKit.Module.Initialize();
var application = Gtk.Application.New("com.sesway.Sesway",Gio.ApplicationFlags.DefaultFlags);
Host? host = null;
var context = new MainLoopContext();
application.OnActivate += (_,_) =>
{
    SynchronizationContext.SetSynchronizationContext(context);
    // A second start reaches the running instance over D-Bus and only brings its window up.
    if (host != null)
    {
        host.Present();
        return;
    }
    host = new Host(application);
    host.Start();
};
return application.Run(args);
