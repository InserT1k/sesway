using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using HostDesk.Core;
using Microsoft.Win32;

namespace HostDesk.App;

internal static class MachinePolicy
{
    private static bool Trusted(SecurityIdentifier id) => id.IsWellKnown(WellKnownSidType.LocalSystemSid)
        || id.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);

    private static bool Protected(FileSystemInfo item)
    {
        if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        FileSystemSecurity acl = item is DirectoryInfo dir ? dir.GetAccessControl() : ((FileInfo)item).GetAccessControl();
        if (acl.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !Trusted(owner)) return false;
        const FileSystemRights write = FileSystemRights.Write | FileSystemRights.ChangePermissions |
            FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.TakeOwnership;
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & write) != 0 &&
                !Trusted((SecurityIdentifier)rule.IdentityReference)) return false;
        }
        return true;
    }

    public static Policy Load(string local)
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var path = new FileInfo(Path.Combine(folder,"HostDesk","policy.json"));
        Dictionary<string,bool> file = [];
        Dictionary<string,bool> registry = [];
        if (path.Exists)
        {
            if (Protected(path.Directory!) && Protected(path))
                file = JsonSerializer.Deserialize<Dictionary<string,bool>>(ProfileExchange.Read(path.FullName),Store.Json)
                    ?? throw new InvalidDataException();
            else new Journal(local).Write("policy","unsafeAcl");
        }
        using var key = Registry.LocalMachine.OpenSubKey(@"Software\Policies\HostDesk");
        if (key != null)
            foreach (var name in key.GetValueNames())
                if (key.GetValue(name) is int flag) registry[name] = flag != 0;
        return Policy.Resolve(file,registry);
    }
}
