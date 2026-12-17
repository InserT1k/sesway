using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace HostDesk.App;

internal static class BundledBrowser
{
    public static string? Prepare(string directory)
    {
        var path = Path.Combine(directory,"WebView2Runtime");
        if (!Directory.Exists(path))
        {
            if (File.Exists(Path.Combine(directory,"webview2-runtime.json")))
                throw new DirectoryNotFoundException(path);
            return null; // Development build.
        }
        if (!File.Exists(Path.Combine(path,"msedgewebview2.exe")))
            throw new FileNotFoundException("Bundled WebView2 is incomplete.");

        // On Windows 10 the fixed-version renderer needs to read this directory as an AppContainer.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))
            GrantRendererReadAccess(new DirectoryInfo(path));
        return path;
    }

    private static void GrantRendererReadAccess(DirectoryInfo directory)
    {
        const FileSystemRights rights = FileSystemRights.ReadAndExecute;
        const InheritanceFlags inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var security = directory.GetAccessControl(AccessControlSections.Access);
        var rules = security.GetAccessRules(true,true,typeof(SecurityIdentifier));
        var changed = false;
        foreach (var identity in new[] { new SecurityIdentifier("S-1-15-2-1"),new SecurityIdentifier("S-1-15-2-2") })
        {
            if (rules.OfType<FileSystemAccessRule>().Any(rule =>
                rule.IdentityReference.Equals(identity) && rule.AccessControlType == AccessControlType.Allow &&
                (rule.FileSystemRights & rights) == rights && (rule.InheritanceFlags & inheritance) == inheritance &&
                !rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly))) continue;
            security.AddAccessRule(new FileSystemAccessRule(identity,rights,inheritance,PropagationFlags.None,AccessControlType.Allow));
            changed = true;
        }
        if (changed) directory.SetAccessControl(security);
    }
}
