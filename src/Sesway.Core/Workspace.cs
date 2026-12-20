using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sesway.Core;

public sealed record Profile(string Name, string Host, string User, int Port = 22,
    string Auth = "password", string Group = "", string Tags = "", string Environment = "",
    string Note = "", string Directory = ".", int KeepAlive = 30, int Timeout = 20,
    int Scrollback = 10000, bool Favorite = false, Guid Id = default, Rdp? Rdp = null, PowerShellOptions? PowerShell = null, Guid? KeyId = null, string StartupCommand = "",
    bool RetryAuto = false, bool Legacy = false, string TerminalType = "xterm-256color", string KeyPath = "", WslOptions? Wsl = null, Guid? Via = null, string Sudo = "auto", Vnc? Vnc = null)
{
    [JsonIgnore]
    public bool LocalShell => PowerShell != null || Wsl != null;

    // RDP and VNC show a remote screen instead of a terminal.
    [JsonIgnore]
    public bool RemoteScreen => Rdp != null || Vnc != null;

    [JsonIgnore]
    public string Endpoint => $"{Host.ToLowerInvariant()}:{Port}";

    public void Validate()
    {
        if (Sudo is not ("auto" or "password" or "ssh" or "nopass" or "off") ||
            Sudo == "ssh" && (Auth != "password" || Legacy || LocalShell || RemoteScreen))
            throw new InvalidDataException();
        if (Via != null && (Via == Id || Via == Guid.Empty || Legacy || Rdp != null || LocalShell)) throw new InvalidDataException();
        Rdp?.Validate();
        Vnc?.Validate();
        // A VNC profile may reach its server through an SSH profile, which then carries the connection.
        if (Vnc != null && (Rdp != null || LocalShell || Legacy || Auth != "password" || KeyId != null || KeyPath != "" || StartupCommand != ""))
            throw new InvalidDataException();
        PowerShell?.Validate();
        Wsl?.Validate();
        if (Wsl != null && (PowerShell != null || Host != "localhost" || User != "WSL" ||
            Auth != "password" || KeyId != null || KeyPath != "" || StartupCommand != "" || Legacy || RetryAuto))
            throw new InvalidDataException();
        if (Rdp != null && LocalShell) throw new InvalidDataException();
        // Most VNC servers ask only for a password, so the user name is optional there.
        if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(User) && Vnc == null
            || string.IsNullOrWhiteSpace(Host) || Uri.CheckHostName(Host) == UriHostNameType.Unknown
            || Host.Any(c => !char.IsLetterOrDigit(c) && !".:-_".Contains(c))
            || Port is < 1 or > 65535 || Timeout is < 1 or > 300 || KeepAlive is < 0 or > 3600
            || Scrollback is < 100 or > 100000 || Auth is not ("password" or "key" or "interactive" or "managed" or "agent")
            || Auth == "managed" && (KeyId == null || KeyId == Guid.Empty)
            || KeyPath == null || KeyPath.Length > 1024 || KeyPath.Any(char.IsControl)
            || KeyPath != "" && (Auth != "key" || !Path.IsPathFullyQualified(KeyPath) || KeyPath.StartsWith(@"\") || KeyPath.StartsWith("//"))
            || TerminalType is not ("xterm-256color" or "xterm" or "vt100")
            || new[] { Name, Host, User, Group, Tags, Environment, Directory, Note, StartupCommand }
                .Any(s => s is null || s.Length > 1024 || s.Any(char.IsControl)))
            throw new InvalidDataException();
    }
}

public sealed record HostKey(string Algorithm, string Sha256, string Md5, DateTimeOffset Saved);
public enum Trust { Cancel, Once, Save, Replace }
public sealed record SavedTab(Guid Profile, string Label, string? Icon = null, string? Color = null);
public sealed record Layout(SavedTab[] Tabs, int Active, int Companion, string Direction, int Split, bool Grid = false)
{
    public void Validate()
    {
        if (Tabs == null || Tabs.Length > 20 || Direction is not ("" or "horizontal" or "vertical") ||
            Split is < 20 or > 80 || Active < -1 || Companion < -1 ||
            Active >= Tabs.Length || Companion >= Tabs.Length ||
            Companion >= 0 && Companion == Active ||
            Tabs.Any(tab => tab == null || tab.Profile == Guid.Empty || tab.Label == null ||
                tab.Icon?.Length > 40 || tab.Color?.Length > 16 || tab.Label.Length > 120 || tab.Label.Any(char.IsControl)))
            throw new InvalidDataException();
    }
}
public sealed record Workspace
{
    public int Version { get; init; } = 1;
    public Profile[] Profiles { get; init; } = [];
    public Dictionary<string,string> RdpCertificates { get; init; } = [];
    public Dictionary<string, HostKey> Hosts { get; init; } = [];
    public Guid[] Recent { get; init; } = [];
    public string Theme { get; init; } = "dark";
    public string Language { get; init; } = "uk";
    public Dictionary<string,string> Bindings { get; init; } = [];
    public bool DarkTerminal { get; init; }
    public bool PasteProtection { get; init; } = true;
    public int Sidebar { get; init; } = 304;
    public string[] Folders { get; init; } = [];
    public Dictionary<string,string> Preferences { get; init; } = [];
    public int LockMinutes { get; init; } = 15;

    public Workspace Folder(string before, string after)
    {
        if (before == after || after.Length > 120 || after != after.Trim() || after.Any(char.IsControl))
            throw new InvalidDataException();
        var folders = Folders.Concat(Profiles.Select(p => p.Group)).Where(s => s != "").ToHashSet();
        if (before != "" && !folders.Remove(before) && !folders.Any(f => f.StartsWith(before+"/",StringComparison.Ordinal))) throw new InvalidDataException();
        if (after != "" && folders.Contains(after,StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("duplicate");
        if (after.Length > 0 && after.Split('/').Any(part => string.IsNullOrWhiteSpace(part) || part is "." or ".."))
            throw new InvalidDataException();
        if (before != "" && after.StartsWith(before+"/",StringComparison.Ordinal)) throw new InvalidDataException();
        string Move(string name)
        {
            if (before == "") return name;
            if (name == before) return after;
            if (!name.StartsWith(before+"/",StringComparison.Ordinal)) return name;
            return (after == "" ? "" : after+"/")+name[(before.Length+1)..];
        }
        var moved = folders.Select(Move).ToList();
        if (after != "") moved.Add(after);
        if (moved.Distinct(StringComparer.OrdinalIgnoreCase).Count() != moved.Count)
            throw new InvalidOperationException("duplicate");
        return this with
        {
            Folders = moved.ToArray(),
            Profiles = Profiles.Select(p => p with { Group=Move(p.Group) }).ToArray()
        };
    }
    public int Files { get; init; } = 344;
    public Layout? Layout { get; init; }

    public Workspace Upsert(Profile profile)
    {
        profile.Validate();
        if (profile.Id == Guid.Empty) profile = profile with { Id = Guid.NewGuid() };
        var others = Profiles.Where(p => p.Id != profile.Id);
        if (others.Any(p => p.Name.Equals(profile.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("duplicate");
        return this with { Profiles = [.. others, profile],
            Folders = profile.Group != "" && !Folders.Contains(profile.Group) ? [.. Folders, profile.Group] : Folders };
    }

    public Workspace Remove(Guid id) => this with
    {
        Profiles = Profiles.Where(p => p.Id != id).ToArray(),
        Recent = Recent.Except([id]).ToArray()
    };

    public Workspace Remember(Guid id) => Profiles.Any(p => p.Id == id)
        ? this with { Recent = Recent.Prepend(id).Distinct().Take(8).ToArray() } : this;

    public void Validate()
    {
        Layout?.Validate();
        if (Preferences == null || Preferences.Count > 12 || Preferences.Any(p => p.Value == null || p.Value.Length > 512000))
            throw new InvalidDataException();
        if (Version != 1) throw new NotSupportedException();
        if (Bindings == null || Bindings.Count > 64 || Bindings.Any(pair => pair.Key.Length > 50 || pair.Value == null ||
            !System.Text.RegularExpressions.Regex.IsMatch(pair.Value, @"^Ctrl\+(Shift\+)?([A-Z]|Tab|,)$")))
            throw new InvalidDataException();
        if (Folders == null || Folders.Length > 10000 || Folders.Any(s => string.IsNullOrEmpty(s) || s.Length > 1024 || s.Any(char.IsControl))
            || LockMinutes is < 0 or > 1440) throw new InvalidDataException();
        if (Profiles is null || Profiles.Length > 10000 || Hosts is null || Recent is null
            || RdpCertificates is null || RdpCertificates.Count > 10000
            || RdpCertificates.Any(pair => pair.Key.Length is 0 or > 1030 || pair.Key.Any(char.IsControl)
                || pair.Value is not { Length:64 } || !pair.Value.All(char.IsAsciiHexDigit))
            || Hosts.Any(h => h.Value is null || string.IsNullOrEmpty(h.Value.Sha256))
            || !InterfaceLanguage.IsSupported(Language) || Theme is not ("dark" or "light")
            || Sidebar is < 200 or > 420 || Files is < 240 or > 800)
            throw new InvalidDataException();
        foreach (var profile in Profiles)
        {
            if (profile is null || profile.Id == Guid.Empty) throw new InvalidDataException();
            profile.Validate();
        }
        if (Profiles.DistinctBy(p => p.Id).Count() != Profiles.Length)
            throw new InvalidDataException();
    }
}

// language is the interface language for a workspace that does not exist yet (first start).
public sealed class Store(string directory, Func<byte[],byte[]>? protect = null, Func<byte[],byte[]>? unprotect = null, string language = "uk")
{
    private readonly string initialLanguage = InterfaceLanguage.IsSupported(language) ? language : "uk";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { MaxDepth = 12 };
    private readonly string path = Path.Combine(directory, "workspace.json");
    private const int Limit = 8 * 1024 * 1024;
    private readonly object gate = new();
    public Workspace Current { get; private set; } = new() { Language = InterfaceLanguage.IsSupported(language) ? language : "uk" };

    private static readonly byte[] Header = "HDW2"u8.ToArray();
    private Workspace Read(string file)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length > Limit) throw new InvalidDataException();
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (bytes.AsSpan().StartsWith(Header))
            bytes = (unprotect ?? throw new InvalidDataException())(bytes[Header.Length..]);
        var value = JsonSerializer.Deserialize<Workspace>(bytes, Json) ?? throw new InvalidDataException();
        value.Validate();
        return value with { Folders = value.Folders.Concat(value.Profiles.Select(p => p.Group))
            .Where(s => s != "").Distinct().ToArray() };
    }

    public void Load(Func<bool> recover)
    {
        Directory.CreateDirectory(directory);
        if (!File.Exists(path) && !File.Exists(path + ".bak")) return;
        try { Current = Read(path); }
        catch (Exception e) when (e is JsonException or InvalidDataException or FileNotFoundException)
        {
            if (!recover()) throw new OperationCanceledException();
            var restored = File.Exists(path + ".bak") ? Read(path + ".bak") : new Workspace { Language = initialLanguage };
            if (File.Exists(path)) File.Move(path, path + ".bad-" + Guid.NewGuid());
            Update(_ => restored);
        }
        // Migrate both copies independently, including recovery from an interrupted migration.
        if (protect != null)
        {
            foreach (var file in new[] { path + ".bak", path })
            {
                if (!File.Exists(file)) continue;
                using (var input = File.OpenRead(file))
                {
                    var header = new byte[Header.Length];
                    if (input.Read(header) == header.Length && header.SequenceEqual(Header)) continue;
                }
                var temp = file+"."+Guid.NewGuid();
                try
                {
                    if (new FileInfo(file).Length > Limit) throw new InvalidDataException();
                    var plaintext = File.ReadAllBytes(file);
                    var cipher = protect(plaintext);
                    if (cipher.Length+Header.Length > Limit || unprotect == null || !unprotect(cipher).SequenceEqual(plaintext))
                        throw new InvalidDataException();
                    using (var output = new FileStream(temp,FileMode.CreateNew,FileAccess.Write))
                    {
                        output.Write(Header);
                        output.Write(cipher);
                        output.Flush(true);
                    }
                    File.Move(temp,file,true);
                }
                finally { File.Delete(temp); }
            }
        }
    }

    public Workspace Update(Func<Workspace, Workspace> edit)
    {
        lock (gate)
        {
            var next = edit(Current);
            next.Validate();
            var temp = path + "." + Guid.NewGuid();
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                {
                    if (protect == null) JsonSerializer.Serialize(stream,next,Json);
                    else
                    {
                        stream.Write(Header);
                        stream.Write(protect(JsonSerializer.SerializeToUtf8Bytes(next,Json)));
                    }
                    if (stream.Length > Limit) throw new InvalidDataException();
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
                else File.Move(temp, path);
                return Current = next;
            }
            finally { File.Delete(temp); }
        }
    }

    public bool Verify(string endpoint, HostKey presented, Func<HostKey?, Trust> ask, Action changed)
    {
        var old = Current.Hosts.GetValueOrDefault(endpoint);
        if (old?.Sha256 == presented.Sha256) return true;
        if (old != null) changed();
        var choice = ask(old);
        if (old == null && choice == Trust.Once) return !Current.Hosts.ContainsKey(endpoint);
        if (choice != (old == null ? Trust.Save : Trust.Replace)) return false;
        Update(state =>
        {
            if (state.Hosts.GetValueOrDefault(endpoint) != old) throw new InvalidOperationException();
            return state with { Hosts = new(state.Hosts) { [endpoint] = presented } };
        });
        return true;
    }
}
