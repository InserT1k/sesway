using System.Text;
using System.Text.RegularExpressions;

namespace Sesway.Core;

// Ansible inventories: Sesway profiles out as YAML, INI or YAML inventories in as profiles.
// Passwords never leave Sesway: an inventory only says where a host is and who logs in.
public static class Ansible
{
    public const int MaxHosts = 1000;

    // SSH profiles are the only ones Ansible can use.
    public static bool Usable(Profile p) => !p.LocalShell && !p.RemoteScreen;

    public static string Inventory(IReadOnlyCollection<Profile> all, IEnumerable<Guid> chosen, bool keyFiles)
    {
        var wanted = chosen.ToHashSet();
        var hosts = all.Where(p => wanted.Contains(p.Id) && Usable(p))
            .OrderBy(p => p.Group, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (hosts.Count is 0 or > MaxHosts) throw new InvalidDataException();
        foreach (var p in hosts) p.Validate();

        var names = new Dictionary<Guid,string>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in hosts)
        {
            var name = HostName(p.Name);
            for (var i = 2; !taken.Add(name); i++) name = HostName(p.Name) + "-" + i;
            names[p.Id] = name;
        }

        // Group tree: folders keep their nesting, tags and environment become flat groups.
        var root = new GroupNode();
        foreach (var p in hosts)
        {
            if (p.Group != "")
            {
                var node = root;
                var path = "";
                foreach (var part in p.Group.Split('/'))
                {
                    path = path == "" ? GroupName(part) : path + "_" + GroupName(part);
                    node = node.Child(path);
                }
                node.Hosts.Add(names[p.Id]);
            }
            foreach (var label in p.Tags.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Append(p.Environment.Trim()))
                if (label != "") root.Child(GroupName(label)).Hosts.Add(names[p.Id]);
        }

        var text = new StringBuilder();
        text.Append("# Ansible inventory from Sesway. Passwords are never written here.\n");
        text.Append("all:\n  hosts:\n");
        foreach (var p in hosts)
        {
            text.Append("    ").Append(Key(names[p.Id])).Append(":\n");
            Var(text, "ansible_host", p.Host);
            if (p.Port != 22) text.Append("      ansible_port: ").Append(p.Port).Append('\n');
            Var(text, "ansible_user", p.User);
            if (keyFiles && p.Auth == "key" && p.KeyPath != "") Var(text, "ansible_ssh_private_key_file", p.KeyPath);
            var jump = Jumps(all, p);
            if (jump != "") Var(text, "ansible_ssh_common_args", "-o ProxyJump=" + jump);
        }
        if (root.Children.Count > 0)
        {
            text.Append("  children:\n");
            Write(text, root, 2);
        }
        return text.ToString();
    }

    private sealed class GroupNode
    {
        public readonly SortedDictionary<string,GroupNode> Children = new(StringComparer.Ordinal);
        public readonly SortedSet<string> Hosts = new(StringComparer.Ordinal);
        public GroupNode Child(string name) => Children.TryGetValue(name, out var node) ? node : Children[name] = new();
    }

    private static void Write(StringBuilder text, GroupNode node, int depth)
    {
        var pad = new string(' ', depth * 2);
        foreach (var (name, child) in node.Children)
        {
            text.Append(pad).Append(Key(name)).Append(":\n");
            if (child.Hosts.Count > 0)
            {
                text.Append(pad).Append("  hosts:\n");
                foreach (var host in child.Hosts) text.Append(pad).Append("    ").Append(Key(host)).Append(":\n");
            }
            if (child.Children.Count > 0)
            {
                text.Append(pad).Append("  children:\n");
                Write(text, child, depth + 2);
            }
            if (child.Hosts.Count == 0 && child.Children.Count == 0) text.Append(pad).Append("  hosts: {}\n");
        }
    }

    // ProxyJump lists the first hop first: for host <- b <- a it is "a,b".
    private static string Jumps(IReadOnlyCollection<Profile> all, Profile p)
    {
        List<string> hops = [];
        var seen = new HashSet<Guid> { p.Id };
        var via = p.Via;
        while (via is Guid id && all.FirstOrDefault(x => x.Id == id) is { } hop && seen.Add(id) && hops.Count < 8)
        {
            var host = hop.Host.Contains(':') ? "[" + hop.Host + "]" : hop.Host;
            hops.Insert(0, hop.User + "@" + host + (hop.Port == 22 ? "" : ":" + hop.Port));
            via = hop.Via;
        }
        return string.Join(',', hops);
    }

    private static void Var(StringBuilder text, string key, string value) =>
        text.Append("      ").Append(key).Append(": ").Append(Quote(value)).Append('\n');

    private static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string Key(string name) => Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_.-]*$") ? name : Quote(name);

    public static string HostName(string name)
    {
        var text = Regex.Replace(name.Trim(), @"[^\p{L}\p{N}._-]+", "-").Trim('-', '.');
        return text == "" ? "host" : text;
    }

    // Ansible warns about group names that are not plain identifiers, so Cyrillic is spelled in Latin.
    public static string GroupName(string name)
    {
        var text = new StringBuilder();
        foreach (var c in name.Trim().ToLowerInvariant())
            text.Append(Latin.TryGetValue(c, out var spelled) ? spelled : char.IsAsciiLetterOrDigit(c) ? c.ToString() : "_");
        var result = Regex.Replace(text.ToString(), "_+", "_").Trim('_');
        if (result == "") result = "group";
        return char.IsAsciiDigit(result[0]) ? "g_" + result : result;
    }

    private static readonly Dictionary<char,string> Latin = new()
    {
        ['а']="a",['б']="b",['в']="v",['г']="h",['ґ']="g",['д']="d",['е']="e",['є']="ie",['ж']="zh",['з']="z",
        ['и']="y",['і']="i",['ї']="i",['й']="i",['к']="k",['л']="l",['м']="m",['н']="n",['о']="o",['п']="p",
        ['р']="r",['с']="s",['т']="t",['у']="u",['ф']="f",['х']="kh",['ц']="ts",['ч']="ch",['ш']="sh",['щ']="shch",
        ['ь']="",['ю']="iu",['я']="ia",['ы']="y",['э']="e",['ё']="io",['ъ']="",['\'']="",['’']=""
    };

    // ---- Import ----

    private sealed class Group
    {
        public readonly Dictionary<string,string> Vars = new(StringComparer.Ordinal);
        public readonly Dictionary<string,Dictionary<string,string>> Hosts = new(StringComparer.Ordinal);
        public readonly List<string> Children = [];
    }

    public static SshPreview Parse(string text, string user)
    {
        if (text.Length > 4_000_000) throw new InvalidDataException();
        List<string> warnings = [];
        var groups = new Dictionary<string,Group>(StringComparer.Ordinal);
        Group Get(string name) => groups.TryGetValue(name, out var g) ? g : groups[name] = new();
        if (LooksLikeYaml(text)) ReadYaml(text, Get, warnings);
        else ReadIni(text, Get, warnings);
        return Build(groups, user, warnings);
    }

    // INI has [section] lines; YAML has "key:" lines. A plain list of hosts is INI.
    private static bool LooksLikeYaml(string text)
    {
        var yaml = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';')) continue;
            if (line.StartsWith('[') && line.EndsWith(']')) return false;
            yaml |= line == "---" || Regex.IsMatch(line, @"^[^\s=]+:(\s|$)");
        }
        return yaml;
    }

    private static void ReadIni(string text, Func<string,Group> get, List<string> warnings)
    {
        var section = "ungrouped";
        var kind = "";
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';')) continue;
            if (line.Length > 4096) throw new InvalidDataException();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var header = line[1..^1].Trim();
                var colon = header.IndexOf(':');
                section = colon < 0 ? header : header[..colon];
                kind = colon < 0 ? "" : header[(colon + 1)..];
                if (section == "" || kind is not ("" or "vars" or "children")) throw new InvalidDataException();
                get(section);
                continue;
            }
            var parts = Words(line);
            if (parts.Count == 0) continue;
            switch (kind)
            {
                case "children":
                    get(parts[0]);
                    get(section).Children.Add(parts[0]);
                    break;
                case "vars":
                    var split = line.IndexOf('=');
                    if (split > 0) get(section).Vars[line[..split].Trim()] = Unquote(line[(split + 1)..].Trim());
                    break;
                default:
                    if (parts[0].Contains('[') && parts[0].Contains(':'))
                    {
                        warnings.Add(parts[0] + " · ⚠");
                        break;
                    }
                    var vars = new Dictionary<string,string>(StringComparer.Ordinal);
                    foreach (var pair in parts.Skip(1))
                    {
                        var eq = pair.IndexOf('=');
                        if (eq > 0) vars[pair[..eq]] = Unquote(pair[(eq + 1)..]);
                    }
                    var hosts = get(section).Hosts;
                    if (hosts.TryGetValue(parts[0], out var known)) foreach (var v in vars) known[v.Key] = v.Value;
                    else hosts[parts[0]] = vars;
                    break;
            }
        }
    }

    // Splits "host a=1 b='x y'" on spaces outside quotes.
    private static List<string> Words(string line)
    {
        List<string> words = [];
        var current = new StringBuilder();
        char quote = '\0';
        foreach (var c in line)
        {
            if (quote != '\0') { if (c == quote) quote = '\0'; current.Append(c); continue; }
            if (c is '\'' or '"') { quote = c; current.Append(c); continue; }
            if (c == '#' && current.Length == 0) break;
            if (c is ' ' or '\t') { if (current.Length > 0) { words.Add(current.ToString()); current.Clear(); } continue; }
            current.Append(c);
        }
        if (current.Length > 0) words.Add(current.ToString());
        return words;
    }

    private static string Unquote(string value)
    {
        value = value.Trim();
        if (value.Length >= 2 && (value[0] == '"' && value[^1] == '"' || value[0] == '\'' && value[^1] == '\''))
        {
            var inner = value[1..^1];
            return value[0] == '"' ? inner.Replace("\\\"", "\"").Replace("\\\\", "\\") : inner.Replace("''", "'");
        }
        return value;
    }

    // A small YAML reader for inventories: nested mappings with plain or quoted scalars.
    // Lists and multi-line strings only appear in variables Sesway does not use, so they are skipped.
    private sealed class Node
    {
        public readonly Dictionary<string,Node> Map = new(StringComparer.Ordinal);
        public readonly List<string> Order = [];
        public string? Value;
    }

    private static Node Yaml(string text)
    {
        var root = new Node();
        var stack = new Stack<(int Indent, Node Node)>();
        stack.Push((-1, root));
        var skipDeeper = int.MaxValue;
        foreach (var raw in text.Replace("\t", "  ").Split('\n'))
        {
            var content = raw.TrimEnd('\r');
            var indent = content.Length - content.TrimStart(' ').Length;
            var line = StripComment(content.Trim());
            if (line.Length == 0 || line is "---" or "...") continue;
            if (content.Length > 4096) throw new InvalidDataException();
            if (indent > skipDeeper) continue;
            skipDeeper = int.MaxValue;
            if (line.StartsWith("- ") || line == "-") { skipDeeper = indent - 1; continue; }
            while (stack.Peek().Indent >= indent) stack.Pop();
            var (key, value) = Pair(line);
            var parent = stack.Peek().Node;
            var node = new Node();
            if (!parent.Map.ContainsKey(key)) parent.Order.Add(key);
            parent.Map[key] = node;
            if (value == "") { stack.Push((indent, node)); continue; }
            if (value is "|" or ">" || value.StartsWith("|") || value.StartsWith(">")) { skipDeeper = indent; continue; }
            if (value.StartsWith('{') && value.EndsWith('}'))
            {
                foreach (var item in value[1..^1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    var (k, v) = Pair(item);
                    node.Order.Add(k);
                    node.Map[k] = new Node { Value = Unquote(v) };
                }
                continue;
            }
            if (value.StartsWith('[')) continue;
            node.Value = value is "~" or "null" ? null : Unquote(value);
        }
        return root;
    }

    private static string StripComment(string line)
    {
        if (line.StartsWith('#')) return "";
        char quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '\'' or '"') quote = c;
            else if (c == '#' && i > 0 && line[i - 1] is ' ' or '\t') return line[..i].TrimEnd();
        }
        return line;
    }

    private static (string Key, string Value) Pair(string line)
    {
        var at = -1;
        char quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '\'' or '"' && i == 0) { quote = c; continue; }
            if (c == ':' && (i + 1 == line.Length || line[i + 1] == ' ')) { at = i; break; }
        }
        if (at <= 0) throw new InvalidDataException();
        return (Unquote(line[..at]), line[(at + 1)..].Trim());
    }

    private static void ReadYaml(string text, Func<string,Group> get, List<string> warnings)
    {
        var root = Yaml(text);
        void Visit(string name, Node node, int depth)
        {
            if (depth > 32) throw new InvalidDataException();
            var group = get(name);
            if (node.Map.TryGetValue("vars", out var vars))
                foreach (var key in vars.Order) if (vars.Map[key].Value is { } v) group.Vars[key] = v;
            if (node.Map.TryGetValue("hosts", out var hosts))
                foreach (var host in hosts.Order)
                {
                    if (host.Contains('[') && host.Contains(':')) { warnings.Add(host + " · ⚠"); continue; }
                    var values = group.Hosts.TryGetValue(host, out var known) ? known : group.Hosts[host] = new(StringComparer.Ordinal);
                    var entry = hosts.Map[host];
                    foreach (var key in entry.Order) if (entry.Map[key].Value is { } v) values[key] = v;
                }
            if (node.Map.TryGetValue("children", out var children))
                foreach (var child in children.Order)
                {
                    group.Children.Add(child);
                    Visit(child, children.Map[child], depth + 1);
                }
        }
        foreach (var name in root.Order) Visit(name, root.Map[name], 0);
    }

    private static SshPreview Build(Dictionary<string,Group> groups, string user, List<string> warnings)
    {
        // Each group's chain of parents from the top, without "all".
        var parents = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (var (name, group) in groups)
            foreach (var child in group.Children)
                if (child != name && name != "all") parents.TryAdd(child, name);
        List<string> Chain(string name)
        {
            List<string> chain = [];
            for (var step = name; step is not ("all" or "ungrouped") && chain.Count < 32; step = parents.GetValueOrDefault(step, "all"))
            {
                if (chain.Contains(step)) break;
                chain.Insert(0, step);
            }
            return chain;
        }

        var members = new Dictionary<string,List<string>>(StringComparer.Ordinal);
        var hostVars = new Dictionary<string,Dictionary<string,string>>(StringComparer.Ordinal);
        foreach (var (name, group) in groups)
            foreach (var (host, vars) in group.Hosts)
            {
                if (!members.TryGetValue(host, out var list)) { members[host] = list = []; hostVars[host] = new(StringComparer.Ordinal); }
                list.Add(name);
                foreach (var v in vars) hostVars[host][v.Key] = v.Value;
            }
        if (members.Count > MaxHosts) throw new InvalidDataException();

        List<Profile> profiles = [];
        List<string> jumpArgs = [];
        foreach (var (host, inGroups) in members)
        {
            // Variables: "all" first, then groups from the top down, then the host itself.
            var effective = new Dictionary<string,string>(StringComparer.Ordinal);
            if (groups.TryGetValue("all", out var everyone)) foreach (var v in everyone.Vars) effective[v.Key] = v.Value;
            foreach (var g in inGroups.SelectMany(Chain).Distinct().OrderBy(g => Chain(g).Count).ThenBy(g => g, StringComparer.Ordinal))
                foreach (var v in groups[g].Vars) effective[v.Key] = v.Value;
            foreach (var v in hostVars[host]) effective[v.Key] = v.Value;
            string? Var(params string[] keys) => keys.Select(k => effective.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

            var connection = Var("ansible_connection") ?? "ssh";
            if (connection is not ("ssh" or "smart" or "paramiko" or "paramiko_ssh")) { warnings.Add(host + " · ansible_connection=" + connection); continue; }
            if (Var("ansible_password", "ansible_ssh_pass", "ansible_ssh_password") != null) warnings.Add(host + " · ansible_password ✗");

            var chains = inGroups.Select(Chain).Where(c => c.Count > 0).OrderByDescending(c => c.Count).ToList();
            var folder = chains.Count == 0 ? "" : Folder(chains[0]);
            var tags = string.Join(", ", inGroups.Where(g => g is not ("all" or "ungrouped") && (chains.Count == 0 || !chains[0].Contains(g))).Distinct());
            var keyFile = Var("ansible_ssh_private_key_file", "ansible_private_key_file") ?? "";
            var portText = Var("ansible_port", "ansible_ssh_port");
            var port = portText == null ? 22 : int.TryParse(portText, out var number) ? number : -1;
            var profile = new Profile(host, Var("ansible_host", "ansible_ssh_host") ?? host, Var("ansible_user", "ansible_ssh_user") ?? user, port,
                keyFile == "" ? "password" : "key", Group: folder, Tags: tags.Length > 1024 ? "" : tags,
                KeyPath: keyFile != "" && Path.IsPathFullyQualified(keyFile) && !keyFile.StartsWith(@"\") && !keyFile.StartsWith("//") ? keyFile : "");
            try { profile.Validate(); }
            catch (InvalidDataException) { warnings.Add(host + " · ⚠"); continue; }
            profiles.Add(profile);
            jumpArgs.Add((Var("ansible_ssh_common_args") ?? "") + " " + (Var("ansible_ssh_extra_args") ?? ""));
        }

        // ProxyJump hops are matched to imported hosts by name or address.
        string? Find(string hop)
        {
            var at = hop.LastIndexOf('@');
            var address = at >= 0 ? hop[(at + 1)..] : hop;
            address = address.StartsWith('[') ? address[1..Math.Max(1, address.IndexOf(']'))] : address.Split(':')[0];
            return profiles.FirstOrDefault(p => p.Name.Equals(address, StringComparison.OrdinalIgnoreCase))?.Name
                ?? profiles.FirstOrDefault(p => p.Host.Equals(address, StringComparison.OrdinalIgnoreCase))?.Name;
        }
        var jumps = new string?[profiles.Count];
        var chained = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < profiles.Count; i++)
        {
            var match = Regex.Match(jumpArgs[i], @"(?:-J\s*|ProxyJump[= ])['""]?([^\s'""]+)");
            if (!match.Success) continue;
            var hops = match.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Find).ToList();
            if (hops.Any(h => h == null)) { warnings.Add(profiles[i].Name + " · ProxyJump " + match.Groups[1].Value); continue; }
            jumps[i] = hops[^1];
            for (var h = 1; h < hops.Count; h++) chained.TryAdd(hops[h]!, hops[h - 1]!);
        }
        for (var i = 0; i < profiles.Count; i++)
            if (jumps[i] == null && chained.TryGetValue(profiles[i].Name, out var previous)) jumps[i] = previous;
        return new(profiles.ToArray(), warnings.Take(2000).ToArray(), jumps);
    }

    // "prod" > "prod_web" becomes the folder "prod/web", the way Sesway exports it.
    private static string Folder(List<string> chain)
    {
        List<string> parts = [];
        string? previous = null;
        foreach (var name in chain)
        {
            parts.Add(previous != null && name.StartsWith(previous + "_", StringComparison.Ordinal) && name.Length > previous.Length + 1
                ? name[(previous.Length + 1)..] : name);
            previous = name;
        }
        var folder = string.Join('/', parts);
        return folder.Length > 120 ? "" : folder;
    }
}
