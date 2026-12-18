using AppKit;
using Sesway.Mac;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("macos13.0")]

// The pseudo-terminal helper: a second copy of Sesway that only claims the terminal for the
// shell and execs it. It must not touch AppKit.
if (args.Length > 0 && args[0] == PtyChild.Argument) return PtyChild.Run(args[1..]);

NSApplication.Init();
var application = NSApplication.SharedApplication;
application.ActivationPolicy = NSApplicationActivationPolicy.Regular;
application.Delegate = new AppDelegate();
application.Run();
return 0;
