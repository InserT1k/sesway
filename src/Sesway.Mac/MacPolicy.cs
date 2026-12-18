using System.Text.Json;
using Foundation;
using Sesway.Core;

namespace Sesway.Mac;

// Administrator policy for macOS: /Library/Application Support/Sesway/policy.json, the
// counterpart of %ProgramData%\Sesway\policy.json on Windows and /etc/sesway on Linux.
// The same keys apply. A file is honoured only when root owns it and its folder and nobody
// else can write them.
internal static class MacPolicy
{
    private const string Folder = "/Library/Application Support/Sesway";

    private static bool Protected(string path)
    {
        if (new FileInfo(path).LinkTarget != null || new DirectoryInfo(path).LinkTarget != null) return false;
        var attributes = NSFileManager.DefaultManager.GetAttributes(path,out var error);
        if (error != null || attributes?.OwnerAccountID != 0) return false;
        var mode = File.GetUnixFileMode(path);
        return (mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) == 0;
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
                // Same seed as Windows and Linux, so a profile shared on all systems has one ID.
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
