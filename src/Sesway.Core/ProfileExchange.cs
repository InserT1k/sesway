using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sesway.Core;

public sealed record ProfileExchange(int Version, Profile[] Profiles)
{
    public static byte[] Export(Workspace state) =>
        JsonSerializer.SerializeToUtf8Bytes(new ProfileExchange(1, state.Profiles.Select(Portable).ToArray()), Store.Json);

    private static Profile Portable(Profile p) => p with
    {
        Via = null, KeyId = null, KeyPath = "", StartupCommand = "", Auth = p.Auth == "managed" ? "key" : p.Auth,
        Legacy = false, Sudo = p.Sudo == "ssh" ? "auto" : p.Sudo,
        Rdp = p.Rdp is null ? null : p.Rdp with { Drives = false, Clipboard = false, Admin = false },
        Vnc = p.Vnc is null ? null : p.Vnc with { Clipboard = false }
    };

    public static ProfileExchange Parse(string json)
    {
        var data = JsonSerializer.Deserialize<ProfileExchange>(json, Store.Json);
        if (data?.Version != 1 || data.Profiles is null || data.Profiles.Length > 1000)
            throw new InvalidDataException();
        foreach (var profile in data.Profiles)
        {
            if (profile == null) throw new InvalidDataException();
            profile.Validate();
        }
        return data with { Profiles = data.Profiles.Select(Portable).ToArray() };
    }

    // keys: the operator asked to keep the key file paths shown in the preview.
    public static Workspace Merge(Workspace current, Profile[] incoming, string[] decisions, string?[]? jumps = null, bool keys = false)
    {
        if (incoming.Length != decisions.Length || incoming.Length > 1000 || jumps != null && jumps.Length != incoming.Length)
            throw new InvalidDataException();
        for (var i = 0; i < incoming.Length; i++)
        {
            var profile = incoming[i];
            if (decisions[i] == "skip") continue;
            var match = current.Profiles.FirstOrDefault(p =>
                p.Name.Equals(profile.Name, StringComparison.OrdinalIgnoreCase));
            var id = decisions[i] switch
            {
                "add" when match == null => Guid.Empty,
                "replace" when match != null => match.Id,
                _ => throw new InvalidOperationException("duplicate")
            };
            var portable = Portable(profile) with { Id = id };
            if (keys && portable.Auth == "key") portable = portable with { KeyPath = profile.KeyPath };
            current = current.Upsert(portable);
        }
        return jumps == null ? current : Link(current, incoming, decisions, jumps);
    }

    // Resolve ProxyJump aliases by name after every imported profile has an id.
    private static Workspace Link(Workspace current, Profile[] incoming, string[] decisions, string?[] jumps)
    {
        Profile? Find(string name) => current.Profiles.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        for (var i = 0; i < incoming.Length; i++)
        {
            if (decisions[i] == "skip" || string.IsNullOrWhiteSpace(jumps[i])) continue;
            var target = Find(incoming[i].Name);
            var gateway = Find(jumps[i]!);
            if (target == null || gateway == null || gateway.Id == target.Id || gateway.Rdp != null
                || gateway.Vnc != null
                || gateway.LocalShell || gateway.Legacy || target.Rdp != null || target.LocalShell) continue;
            var seen = new HashSet<Guid> { target.Id };
            var step = gateway;
            var loop = false;
            while (step != null)
            {
                if (!seen.Add(step.Id)) { loop = true; break; }
                step = step.Via is Guid next ? current.Profiles.FirstOrDefault(p => p.Id == next) : null;
            }
            if (!loop) current = current.Upsert(target with { Via = gateway.Id });
        }
        return current;
    }

    public static string Read(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 1024 * 1024) throw new InvalidDataException();
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
        return reader.ReadToEnd();
    }
}

public sealed record SshPreview(Profile[] Profiles, string[] Warnings, string?[]? Jumps = null);

public static class OpenSshConfig
{
    private sealed record Block(string[] Patterns, Dictionary<string,string> Values)
    {
        public bool Matches(string alias)
        {
            bool included = false;
            foreach (var pattern in Patterns)
            {
                bool exclude = pattern.StartsWith('!');
                var glob = exclude ? pattern[1..] : pattern;
                if (!System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(glob, alias)) continue;
                if (exclude) return false;
                included = true;
            }
            return included;
        }
    }

    public static SshPreview Parse(string config, string user)
    {
        List<Block> blocks = [];
        List<string> warnings = [];
        HashSet<string> aliases = new(StringComparer.OrdinalIgnoreCase);
        Block current = new(["*"],new());
        blocks.Add(current);
        foreach (var raw in config.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.Length > 4096 || blocks.Count > 2000 || aliases.Count > 1000 || warnings.Count > 2000)
                throw new InvalidDataException();
            var split = line.IndexOfAny([' ', '\t', '=']);
            if (split < 1) throw new InvalidDataException();
            var key = line[..split].ToLowerInvariant();
            if (!Regex.IsMatch(key, "^[a-z][a-z0-9-]{0,63}$")) throw new InvalidDataException();
            var value = line[split..].TrimStart(' ', '\t', '=').Split('#')[0].Trim().Trim('"');
            if (key == "host")
            {
                var names = value.Split([' ', '\t'],StringSplitOptions.RemoveEmptyEntries);
                if (names.Length is 0 or > 64) throw new InvalidDataException();
                current = new(names,new());
                blocks.Add(current);
                foreach (var name in names)
                    if (!name.StartsWith('!') && !name.Contains('*') && !name.Contains('?')) aliases.Add(name);
                continue;
            }
            if (key is "hostname" or "user" or "port" or "identityfile" or "identitiesonly"
                or "serveraliveinterval" or "connecttimeout" or "proxyjump")
            {
                current.Values.TryAdd(key, value);
                continue;
            }
            warnings.Add(string.Join(' ',current.Patterns) + " · " + key);
            if (key == "match") current = new(["Match"],new());
        }

        List<Profile> profiles = [];
        List<string?> jumps = [];
        Dictionary<string,string> chained = new(StringComparer.OrdinalIgnoreCase);
        foreach (var alias in aliases)
        {
            Dictionary<string,string> fields = [];
            foreach (var block in blocks.Where(block => block.Matches(alias)))
                foreach (var field in block.Values) fields.TryAdd(field.Key, field.Value);
            string Field(string key, string fallback) => fields.GetValueOrDefault(key,fallback);
            int Number(string key, int fallback) => fields.ContainsKey(key)
                ? int.TryParse(fields[key],out var value) ? value : -1 : fallback;
            var useKey = fields.ContainsKey("identityfile") || Field("identitiesonly","no").Equals("yes",StringComparison.OrdinalIgnoreCase);
            var profile = new Profile(alias, Field("hostname",alias).Replace("%h",alias),Field("user",user),
                Number("port",22), useKey ? "key" : "password",
                KeepAlive:Number("serveraliveinterval",30),Timeout:Number("connecttimeout",20));
            try { profile.Validate(); }
            catch (InvalidDataException) { warnings.Add(alias + " · ⚠"); continue; }
            profiles.Add(profile);
            string? jump = null;
            var proxy = Field("proxyjump","none");
            if (!proxy.Equals("none",StringComparison.OrdinalIgnoreCase))
            {
                // ProxyJump a,b: connect a, then b through a, then this host through b.
                var hops = proxy.Split(',',StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (hops.Length > 0 && hops.All(aliases.Contains))
                {
                    jump = hops[^1];
                    for (var i = 1; i < hops.Length; i++) chained.TryAdd(hops[i],hops[i-1]);
                }
                else warnings.Add(alias + " · ProxyJump " + proxy);
            }
            jumps.Add(jump);
        }
        for (var i = 0; i < profiles.Count; i++)
            if (jumps[i] == null && chained.TryGetValue(profiles[i].Name,out var previous)) jumps[i] = previous;
        return new(profiles.ToArray(),warnings.ToArray(),jumps.ToArray());
    }
}
