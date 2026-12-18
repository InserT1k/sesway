using System.Text.Json;
using Sesway.Core;

namespace Sesway.Linux;

// Administrator policy for Linux: /etc/sesway/policy.json, the counterpart of
// %ProgramData%\Sesway\policy.json and HKLM\Software\Policies\Sesway on Windows.
// A file is honoured only when root owns it and its folder and nobody else can write them.
internal static class LinuxPolicy
{
    private const string Folder = "/etc/sesway";

    private static bool Protected(string path)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget != null) return false;
        if (Owner(path) != 0) return false;
        var mode = File.GetUnixFileMode(path);
        return (mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) == 0;
    }

    private static uint Owner(string path)
    {
        // The struct layout below is the x86_64 one; anything else counts as untrusted.
        if (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64
            || Native.stat(path,out var status) != 0) return uint.MaxValue;
        return status.Owner;
    }

    public static (Policy Policy, Profile[] Shared) Load(string local)
    {
        var path = Path.Combine(Folder,"policy.json");
        Dictionary<string,bool> file = [];
        string? shared = null;
        if (File.Exists(path))
        {
            try
            {
                if (Protected(Folder) && Protected(path))
                {
                    using var doc = JsonDocument.Parse(ProfileExchange.Read(path));
                    foreach (var entry in doc.RootElement.EnumerateObject())
                    {
                        if (entry.Value.ValueKind is JsonValueKind.True or JsonValueKind.False) file[entry.Name] = entry.Value.GetBoolean();
                        else if (entry.Name == "SharedProfiles" && entry.Value.ValueKind == JsonValueKind.String) shared = entry.Value.GetString();
                    }
                }
                else new Journal(local).Write("policy","unsafeAcl");
            }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
            {
                new Journal(local).Write("policy","invalid");
            }
        }
        // WSL is a Windows feature: switch it off the same way an administrator would.
        file["DisableWsl"] = true;
        var policy = Policy.Resolve(file,[]);
        if (string.IsNullOrWhiteSpace(shared)) return (policy,[]);
        try
        {
            if (!Path.IsPathFullyQualified(shared)) throw new InvalidDataException();
            var sharedFile = Directory.Exists(shared) ? Path.Combine(shared,"profiles.json") : shared;
            if (!Protected(sharedFile) || !Protected(Path.GetDirectoryName(sharedFile)!))
            {
                new Journal(local).Write("sharedProfiles","unsafeAcl");
                return (policy,[]);
            }
            var profiles = ProfileExchange.Parse(ProfileExchange.Read(sharedFile)).Profiles;
            var byName = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sharedProfiles = profiles.Where(p => byName.Add(p.Name)).Select(p =>
            {
                // Same seed as Windows, so a profile shared on both systems has one ID.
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
