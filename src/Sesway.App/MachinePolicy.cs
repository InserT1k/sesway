using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Sesway.Core;
using Microsoft.Win32;

namespace Sesway.App;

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

    public static (Policy Policy, Profile[] Shared) Load(string local)
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        // Policies written for HostDesk keep applying until an administrator moves them to Sesway.
        var path = new FileInfo(Path.Combine(folder,"Sesway","policy.json"));
        if (!path.Exists && !Directory.Exists(path.DirectoryName)) path = new FileInfo(Path.Combine(folder,AppFolders.LegacyName,"policy.json"));
        Dictionary<string,bool> file = [];
        Dictionary<string,bool> registry = [];
        string? shared = null;
        if (path.Exists)
        {
            try
            {
                if (Protected(path.Directory!) && Protected(path))
                {
                    using var doc = JsonDocument.Parse(ProfileExchange.Read(path.FullName));
                    foreach (var entry in doc.RootElement.EnumerateObject())
                    {
                        if (entry.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            file[entry.Name] = entry.Value.GetBoolean();
                        else if (entry.Name == "SharedProfiles" && entry.Value.ValueKind == JsonValueKind.String)
                            shared = entry.Value.GetString();
                    }
                }
                else new Journal(local).Write("policy","unsafeAcl");
            }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
            {
                new Journal(local).Write("policy","invalid");
            }
        }
        using var key = Registry.LocalMachine.OpenSubKey(@"Software\Policies\Sesway")
            ?? Registry.LocalMachine.OpenSubKey(@"Software\Policies\" + AppFolders.LegacyName);
        if (key != null)
            foreach (var name in key.GetValueNames())
                if (key.GetValue(name) is int flag) registry[name] = flag != 0;
        if (key?.GetValue("SharedProfiles") is string overridePath) shared = overridePath;
        var policy = Policy.Resolve(file,registry);
        if (string.IsNullOrWhiteSpace(shared)) return (policy,[]);
        try
        {
            if (!Path.IsPathFullyQualified(shared) || shared.StartsWith(@"\\?\") || shared.StartsWith(@"\\.\"))
                throw new InvalidDataException();
            var sharedFile = Directory.Exists(shared) ? Path.Combine(shared,"profiles.json") : shared;
            var profileFile = new FileInfo(sharedFile);
            if (!Protected(profileFile) || !Protected(profileFile.Directory!))
            {
                new Journal(local).Write("sharedProfiles","unsafeAcl");
                return (policy,[]);
            }
            var profiles = ProfileExchange.Parse(ProfileExchange.Read(sharedFile)).Profiles;
            var byName = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sharedProfiles = profiles.Where(p => byName.Add(p.Name)).Select(p =>
            {
                // Keep the HostDesk-era seed so shared profile IDs, saved passwords and pins survive the rename.
                var identity = "HostDesk shared profile:" + p.Name.ToUpperInvariant();
                var digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity));
                return p with { Id = new Guid(digest.AsSpan(0,16)) };
            }).ToArray();
            new Journal(local).Write("sharedProfiles","success");
            return (policy,sharedProfiles);
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException or ArgumentException)
        {
            new Journal(local).Write("sharedProfiles","invalid");
            return (policy,[]);
        }
    }
}
