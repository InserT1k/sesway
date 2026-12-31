using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Sesway.Core;

// Server lists from other connection managers. Passwords and redirections are never taken over:
// every profile goes through the same safe import as Sesway JSON.
public static class ForeignImport
{
    public const int MaxBytes = 8 * 1024 * 1024;
    private const int MaxProfiles = 1000;

    private sealed class Batch(string user)
    {
        public readonly List<Profile> Profiles = [];
        public readonly List<string> Warnings = [];
        private readonly HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        public string User { get; } = user;

        // The saved name, or null when Sesway cannot keep the profile.
        public string? Add(Profile profile, string source)
        {
            if (Profiles.Count >= MaxProfiles) throw new InvalidDataException();
            var name = Clean(profile.Name);
            if (name.Length == 0) name = profile.Host;
            if (name.Length > 120) name = name[..120];
            var unique = name;
            for (var i = 2; !names.Add(unique); i++) unique = $"{name} ({i})";
            profile = profile with
            {
                Name = unique, User = string.IsNullOrWhiteSpace(profile.User) ? profile.Vnc != null ? "" : User : profile.User.Trim(),
                Note = Clean(profile.Note), Group = Folder(profile.Group),
                Rdp = profile.Rdp is null ? null : profile.Rdp with { Drives = false, Clipboard = false, Admin = false },
                Vnc = profile.Vnc is null ? null : profile.Vnc with { Clipboard = false }
            };
            if (profile.Rdp is { } rdp)
            {
                try { rdp.Validate(); }
                catch (InvalidDataException)
                {
                    // Keep the server and let the operator fill in a domain or gateway Sesway cannot read.
                    profile = profile with { Rdp = rdp with { Domain = "", Gateway = "" } };
                    Warnings.Add(source + " · domain/gateway");
                }
            }
            try
            {
                profile.Validate();
                Profiles.Add(profile);
                return unique;
            }
            catch (InvalidDataException) { Warnings.Add(source + " · ⚠"); }
            return null;
        }
    }

    private static string Clean(string? text)
    {
        var value = new string((text ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return value.Length > 1024 ? value[..1024] : value;
    }

    private static string Folder(string path)
    {
        var parts = path.Split('/').Select(part => Clean(part).Replace('\\', '-'))
            .Where(part => part.Length > 0 && part is not ("." or "..")).ToArray();
        var folder = string.Join('/', parts);
        return folder.Length > 120 ? "" : folder;
    }

    private static (string User, string Host) Split(string value)
    {
        var at = value.LastIndexOf('@');
        return at > 0 ? (value[..at], value[(at + 1)..]) : ("", value);
    }

    public static string ReadText(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxBytes) throw new InvalidDataException();
        using var reader = new StreamReader(stream, new UTF8Encoding(false, false), true);
        return reader.ReadToEnd();
    }

    private static XDocument Xml(string text)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxBytes,
            IgnoreComments = true, IgnoreProcessingInstructions = true
        };
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), settings);
            return XDocument.Load(reader);
        }
        catch (XmlException) { throw new InvalidDataException(); }
    }

    private static string? Attr(XElement node, string name) =>
        node.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static string Child(XElement? node, string name) =>
        node?.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? "";

    private static int Port(string? value, int fallback) =>
        int.TryParse(value, out var port) && port is > 0 and < 65536 ? port : fallback;

    private static Rdp Screen(Rdp rdp, string? resolution)
    {
        var size = (resolution ?? "").Split('x', 'X');
        if (size.Length == 2 && int.TryParse(size[0], out var width) && int.TryParse(size[1], out var height)
            && width is >= 200 and <= 8192 && height is >= 200 and <= 8192)
            return rdp with { Screen = "window", Width = width, Height = height };
        return rdp;
    }

    // HKCU\Software\SimonTatham\PuTTY\Sessions, one entry per saved session.
    public static SshPreview Putty(IEnumerable<(string Key, IReadOnlyDictionary<string, object> Values)> sessions, string user)
    {
        var batch = new Batch(user);
        foreach (var (key, values) in sessions)
        {
            var name = Uri.UnescapeDataString(key);
            if (name == "Default Settings") continue;
            string Text(string field) => values.TryGetValue(field, out var value) ? value?.ToString()?.Trim() ?? "" : "";
            var protocol = Text("Protocol");
            if (protocol is not ("" or "ssh"))
            {
                batch.Warnings.Add(name + " · " + protocol);
                continue;
            }
            var (login, host) = Split(Text("HostName"));
            if (host.Length == 0) continue;
            var keyFile = Text("PublicKeyFile");
            if (!Path.IsPathFullyQualified(keyFile) || keyFile.StartsWith(@"\") || keyFile.StartsWith("//")) keyFile = "";
            var keepAlive = int.TryParse(Text("PingIntervalSecs"), out var seconds) && seconds is >= 0 and <= 3600 ? seconds : 30;
            if (Text("ProxyMethod") is not ("" or "0")) batch.Warnings.Add(name + " · proxy");
            batch.Add(new Profile(name, host, Text("UserName") is { Length: > 0 } u ? u : login, Port(Text("PortNumber"), 22),
                keyFile.Length > 0 ? "key" : "password", Group: "PuTTY", KeepAlive: keepAlive, KeyPath: keyFile), name);
        }
        return new(batch.Profiles.ToArray(), batch.Warnings.ToArray());
    }

    // mRemoteNG confCons.xml. Inherited user names, domains and gateways come from the parent folder.
    public static SshPreview MRemoteNg(string xml, string user)
    {
        var root = Xml(xml).Root ?? throw new InvalidDataException();
        if (string.Equals(Attr(root, "FullFileEncryption"), "true", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("importEncrypted");
        var batch = new Batch(user);
        void Visit(XElement container, string folder, Dictionary<string, string> inherited, int depth)
        {
            if (depth > 32) throw new InvalidDataException();
            foreach (var node in container.Elements().Where(e => e.Name.LocalName == "Node"))
            {
                var name = Attr(node, "Name") ?? "";
                Dictionary<string, string> values = new(inherited);
                foreach (var field in new[] { "Username", "Domain", "RDGatewayHostname", "RDGatewayUsageMethod", "Port", "Protocol", "Resolution" })
                {
                    var own = Attr(node, field);
                    var inherit = string.Equals(Attr(node, "Inherit" + field), "true", StringComparison.OrdinalIgnoreCase);
                    if (!inherit && own != null) values[field] = own;
                    else if (!inherit) values.Remove(field);
                }
                if (string.Equals(Attr(node, "Type"), "Container", StringComparison.OrdinalIgnoreCase))
                {
                    Visit(node, folder.Length == 0 ? name.Replace('/', '-') : folder + "/" + name.Replace('/', '-'), values, depth + 1);
                    continue;
                }
                var host = Attr(node, "Hostname")?.Trim() ?? "";
                if (host.Length == 0) continue;
                string Value(string field) => values.GetValueOrDefault(field, "");
                var note = Attr(node, "Descr") ?? "";
                switch (Value("Protocol").ToUpperInvariant())
                {
                    case "RDP":
                        var usage = Value("RDGatewayUsageMethod");
                        var gateway = usage is "Always" or "Detect" ? Value("RDGatewayHostname") : "";
                        var screen = Value("Resolution").Equals("Fullscreen", StringComparison.OrdinalIgnoreCase)
                            ? new Rdp(Value("Domain"), gateway)
                            : Screen(new Rdp(Value("Domain"), gateway, "window"), Value("Resolution"));
                        batch.Add(new Profile(name, host, Value("Username"), Port(Value("Port"), 3389), Group: folder,
                            Note: note, Rdp: screen), name);
                        break;
                    case "SSH2":
                        batch.Add(new Profile(name, host, Value("Username"), Port(Value("Port"), 22), Group: folder, Note: note), name);
                        break;
                    case "VNC":
                        batch.Add(new Profile(name, host, Value("Username"), Port(Value("Port"), 5900), Group: folder, Note: note,
                            Vnc: new Vnc()), name);
                        break;
                    default:
                        batch.Warnings.Add(name + " · " + Value("Protocol"));
                        break;
                }
            }
        }
        Visit(root, "", [], 0);
        return new(batch.Profiles.ToArray(), batch.Warnings.ToArray());
    }

    // Remote Desktop Connection Manager .rdg, schema 1 (2.2) and 3 (2.7 and later).
    public static SshPreview Rdcman(string xml, string user)
    {
        var root = Xml(xml).Root ?? throw new InvalidDataException();
        if (root.Name.LocalName != "RDCMan") throw new InvalidDataException();
        var batch = new Batch(user);
        static XElement? Section(XElement node, string name) =>
            node.Elements().FirstOrDefault(e => e.Name.LocalName == name);
        static string Name(XElement node) =>
            Child(Section(node, "properties"), "name") is { Length: > 0 } name ? name : Child(node, "name");
        // The nearest explicit setting wins. inherit="FromParent" or a missing section looks further up.
        static XElement? Settings(XElement node, string name)
        {
            for (var current = node; current != null; current = current.Parent)
            {
                var section = Section(current, name) ?? Section(Section(current, "properties") ?? current, name);
                if (section != null && !string.Equals((string?)section.Attribute("inherit"), "FromParent", StringComparison.OrdinalIgnoreCase))
                    return section;
            }
            return null;
        }
        foreach (var server in root.Descendants().Where(e => e.Name.LocalName == "server"))
        {
            var properties = Section(server, "properties") ?? server;
            var host = Child(properties, "name");
            if (host.Length == 0) continue;
            var display = Child(properties, "displayName");
            var groups = server.Ancestors().Where(e => e.Name.LocalName == "group").Reverse()
                .Select(group => Name(group).Replace('/', '-')).Where(n => n.Length > 0);
            var logon = Settings(server, "logonCredentials");
            var connection = Settings(server, "connectionSettings");
            var gateway = Settings(server, "gatewaySettings");
            var useGateway = Child(gateway, "enabled").Equals("True", StringComparison.OrdinalIgnoreCase);
            var name = display.Length > 0 ? display : host;
            batch.Add(new Profile(name, host, Child(logon, "userName"), Port(Child(connection, "port"), 3389),
                Group: string.Join('/', groups), Note: Child(properties, "comment"),
                Rdp: new Rdp(Child(logon, "domain"), useGateway ? Child(gateway, "hostName") : "")), name);
        }
        return new(batch.Profiles.ToArray(), batch.Warnings.ToArray());
    }

    // One or more .rdp files saved by mstsc.
    public static SshPreview RdpFiles(IEnumerable<(string Name, string Text)> files, string user)
    {
        var batch = new Batch(user);
        foreach (var (file, text) in files)
        {
            Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
            foreach (var line in text.Split('\n'))
            {
                var parts = line.Trim().Split(':', 3);
                if (parts.Length == 3) values.TryAdd(parts[0].Trim(), parts[2].Trim());
            }
            var address = values.GetValueOrDefault("full address", "");
            if (address.Length == 0)
            {
                batch.Warnings.Add(file + " · ⚠");
                continue;
            }
            var host = address;
            var port = 3389;
            if (address.StartsWith('['))
            {
                var end = address.IndexOf(']');
                if (end < 0) { batch.Warnings.Add(file + " · ⚠"); continue; }
                host = address[1..end];
                if (address.Length > end + 2 && address[end + 1] == ':') port = Port(address[(end + 2)..], -1);
            }
            else if (address.Count(c => c == ':') == 1)
            {
                host = address[..address.IndexOf(':')];
                port = Port(address[(address.IndexOf(':') + 1)..], -1);
            }
            var account = values.GetValueOrDefault("username", "");
            var domain = "";
            if (account.Contains('\\'))
            {
                domain = account[..account.IndexOf('\\')];
                account = account[(account.IndexOf('\\') + 1)..];
            }
            var gateway = values.GetValueOrDefault("gatewayusagemethod", "0") is "1" or "2"
                ? values.GetValueOrDefault("gatewayhostname", "") : "";
            var rdp = new Rdp(domain, gateway);
            if (values.GetValueOrDefault("use multimon") == "1") rdp = rdp with { Screen = "multi" };
            else if (values.GetValueOrDefault("screen mode id") == "1")
                rdp = Screen(rdp with { Screen = "window" },
                    values.GetValueOrDefault("desktopwidth", "") + "x" + values.GetValueOrDefault("desktopheight", ""));
            batch.Add(new Profile(file, host, account, port, Group: "RDP", Rdp: rdp), file);
        }
        return new(batch.Profiles.ToArray(), batch.Warnings.ToArray());
    }

    // MobaXterm keeps its files in the Windows ANSI code page, newer ones may be UTF-8.
    public static string ReadAnsiText(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxBytes) throw new InvalidDataException();
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble)) return Encoding.Unicode.GetString(bytes.AsSpan(2));
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException)
        {
            // Code page 0 is the one this Windows uses. Elsewhere, or when that is UTF-8, assume Cyrillic Windows.
            var ansi = CodePagesEncodingProvider.Instance.GetEncoding(0);
            if (ansi == null || ansi.CodePage == Encoding.UTF8.CodePage) ansi = CodePagesEncodingProvider.Instance.GetEncoding(1251)!;
            return ansi.GetString(bytes);
        }
    }

    private static readonly string[] MobaTypes = ["SSH", "Telnet", "Rsh", "XDMCP", "RDP", "VNC", "FTP", "SFTP", "Serial",
        "File", "Shell", "Browser", "Mosh", "AWS S3", "WSL"];

    // RDP resolutions 2 and up as MobaXterm numbers them; 0 and 1 fit the window or the screen.
    private static readonly string[] MobaScreens = ["", "", "640x480", "800x600", "1024x768", "1152x864", "1280x720", "1280x968",
        "1280x1024", "1400x1050", "1600x1200", "1920x1080", "1276x936", "1916x988", "1920x1200", "1280x800", "1360x768",
        "1366x768", "1440x900", "1536x864", "1600x900", "1680x1050", "2048x1152", "2560x1080", "2560x1440", "3440x1440", "3840x2160"];

    private sealed record MobaHop(string Host, int Port, string User, string Key);

    // The [Bookmarks] sections of MobaXterm.ini, .mobaconf, .mxtsessions and .moba files. One session is
    // "name=#icon#type%host%port%user%…#terminal font and colors#start mode#comment#tab color".
    // [Passwords] and the encrypted half of [Credentials] are never looked at.
    public static SshPreview MobaXterm(string text, string user)
    {
        var batch = new Batch(user);
        List<(string Source, string Folder, string Comment, string[] Fields)> sessions = [];
        Dictionary<string, string> accounts = new(StringComparer.OrdinalIgnoreCase);
        var section = "";
        var folder = "";
        var known = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length > 65536) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1];
                folder = "";
                known |= section.StartsWith("Bookmarks", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (section.Equals("Credentials", StringComparison.OrdinalIgnoreCase))
            {
                // name=account:encrypted password. Only the account is kept.
                var equals = line.IndexOf('=');
                var colon = line.LastIndexOf(':');
                if (equals > 0 && colon > equals) accounts.TryAdd(line[..equals].Trim(), line[(equals + 1)..colon].Trim());
                continue;
            }
            // A .moba file is a single session line without any section.
            if (section != "" && !section.StartsWith("Bookmarks", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("SubRep=", StringComparison.OrdinalIgnoreCase))
            {
                folder = line[7..].Trim().Replace('/', '-').Replace('\\', '/');
                continue;
            }
            var mark = Regex.Match(line, @"^(.+?)=\s*(?:;[^#]*)?#\d+#");
            if (!mark.Success) continue;
            known = true;
            if (sessions.Count >= MaxProfiles) throw new InvalidDataException();
            var parts = line[mark.Length..].Split('#');
            sessions.Add((Plain(mark.Groups[1].Value), folder, parts.Length > 3 ? Plain(parts[3]).Trim() : "", parts[0].Split('%')));
        }
        if (!known) throw new InvalidDataException();

        string Account(string value)
        {
            value = value.Trim();
            if (value.Equals("<default>", StringComparison.OrdinalIgnoreCase)) return "";
            // "[name]" points to a saved credential.
            return value.Length > 2 && value[0] == '[' && value[^1] == ']' ? accounts.GetValueOrDefault(value[1..^1], "") : value;
        }
        static string KeyFile(string value)
        {
            var path = Plain(value).Trim();
            if (path.StartsWith("_CurrentDrive_", StringComparison.OrdinalIgnoreCase))
                path = "C:" + path["_CurrentDrive_".Length..].TrimStart(':');
            foreach (var (name, special) in new[] { ("_ProfileDir_", Environment.SpecialFolder.UserProfile),
                ("_MyDocuments_", Environment.SpecialFolder.MyDocuments) })
                if (OperatingSystem.IsWindows() && path.StartsWith(name, StringComparison.OrdinalIgnoreCase))
                    path = Environment.GetFolderPath(special) + path[name.Length..];
            return path;
        }
        // Another computer's path still tells which key it was, so it stays in the note.
        static Profile WithKey(Profile profile, string key)
        {
            if (key == "") return profile;
            var usable = key.Length <= 1024 && !key.Any(char.IsControl) && Path.IsPathFullyQualified(key)
                && !key.StartsWith(@"\") && !key.StartsWith("//");
            return profile with { Auth = "key", KeyPath = usable ? key : "",
                Note = profile.Note + (profile.Note == "" ? "" : " · ") + "MobaXterm: " + key };
        }

        List<(string Name, MobaHop[] Hops)> routed = [];
        Dictionary<(string, int, string), string> direct = [];
        foreach (var (source, group, comment, fields) in sessions)
        {
            string Field(int index) => index < fields.Length ? fields[index].Trim() : "";
            MobaHop[] Hops(int hosts, int ports, int users, int keys)
            {
                static string[] List(string value) => value.Split("__PIPE__");
                var (host, port, login, key) = (List(Field(hosts)), List(Field(ports)), List(Field(users)), List(Field(keys)));
                return host.Select((name, i) => new MobaHop(name.Trim(), Port(port.ElementAtOrDefault(i), 22),
                    Account(login.ElementAtOrDefault(i) ?? ""), KeyFile(key.ElementAtOrDefault(i) ?? "")))
                    .Where(hop => hop.Host != "").ToArray();
            }
            var type = int.TryParse(Field(0), out var number) && number >= 0 && number < MobaTypes.Length ? MobaTypes[number] : "?";
            var host = Field(1);
            if (type == "WSL")
            {
                // Only the distribution is known. MobaXterm writes "Default" for the standard one.
                var name = WslOptions.ValidDistribution(host) && !host.Equals("Default", StringComparison.OrdinalIgnoreCase) ? host : "";
                batch.Add(new Profile(source, "localhost", "WSL", Group: group, Note: comment, Wsl: new WslOptions(name)), source);
                continue;
            }
            if (type is not ("SSH" or "SFTP" or "RDP" or "VNC"))
            {
                batch.Warnings.Add(source + " · " + type);
                continue;
            }
            if (host.Length == 0) { batch.Warnings.Add(source + " · ⚠"); continue; }
            Profile profile;
            MobaHop[] hops = [];
            switch (type)
            {
                case "SSH":
                    profile = WithKey(new Profile(source, host, Account(Field(3)), Port(Field(2), 22), Group: group, Note: comment),
                        KeyFile(Field(14)));
                    hops = Hops(8, 9, 10, 15);
                    if (Field(7) != "") batch.Warnings.Add(source + " · startup command");
                    if (Field(19) is not ("" or "0")) batch.Warnings.Add(source + " · proxy");
                    break;
                case "SFTP":
                    profile = WithKey(new Profile(source, host, Account(Field(3)), Port(Field(2), 22), Group: group, Note: comment),
                        KeyFile(Field(9)));
                    if (Field(6).StartsWith('/')) profile = profile with { Directory = Plain(Field(6)) };
                    if (Field(10) is not ("" or "0")) batch.Warnings.Add(source + " · proxy");
                    break;
                case "RDP":
                    var account = Account(Field(3));
                    var domain = "";
                    if (account.Contains('\\'))
                    {
                        domain = account[..account.IndexOf('\\')];
                        account = account[(account.IndexOf('\\') + 1)..];
                    }
                    var rdp = new Rdp(domain, Field(20));
                    if (int.TryParse(Field(10), out var size) && size > 1 && size < MobaScreens.Length) rdp = Screen(rdp, MobaScreens[size]);
                    profile = new Profile(source, host, account, Port(Field(2), 3389), Group: group, Note: comment, Rdp: rdp);
                    if (Field(13) != "") batch.Warnings.Add(source + " · SSH gateway");
                    break;
                default:
                    profile = new Profile(source, host, "", Port(Field(2), 5900), Group: group, Note: comment,
                        Vnc: new Vnc(ViewOnly: Field(4) == "-1"));
                    hops = Hops(5, 6, 7, 8);
                    break;
            }
            if (batch.Add(profile, source) is not { } saved) continue;
            if (hops.Length > 0) routed.Add((saved, hops));
            else if (type == "SSH") direct.TryAdd((host.ToLowerInvariant(), profile.Port, profile.User), saved);
        }

        // Gateways become bastion profiles: a session already in the list when it is reached directly,
        // otherwise a new profile next to the first session that needs it.
        Dictionary<string, string?> jumps = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> chains = [];
        foreach (var (name, hops) in routed)
        {
            string? previous = null;
            var chain = "";
            foreach (var hop in hops)
            {
                chain += $"{hop.User}@{hop.Host.ToLowerInvariant()}:{hop.Port}\n";
                if (!chains.TryGetValue(chain, out var gateway))
                {
                    if (previous != null || !direct.TryGetValue((hop.Host.ToLowerInvariant(), hop.Port, hop.User), out gateway))
                    {
                        var group = batch.Profiles.First(p => p.Name == name).Group;
                        gateway = batch.Add(WithKey(new Profile("bastion " + hop.Host, hop.Host, hop.User, hop.Port, Group: group), hop.Key), hop.Host);
                        if (gateway == null) { previous = null; break; }
                        jumps[gateway] = previous;
                    }
                    chains[chain] = gateway;
                }
                previous = gateway;
            }
            if (previous == null) batch.Warnings.Add(name + " · SSH gateway");
            jumps[name] = previous;
        }
        return new(batch.Profiles.ToArray(), batch.Warnings.ToArray(),
            jumps.Count == 0 ? null : batch.Profiles.Select(p => jumps.GetValueOrDefault(p.Name)).ToArray());
    }

    // Characters that MobaXterm uses as separators are spelled out inside values.
    private static string Plain(string value) => value.Replace("__DIEZE__", "#").Replace("__PERCENT__", "%")
        .Replace("__PTVIRG__", ";").Replace("__DBLQUO__", "\"").Replace("__PIPE__", "|").Replace("__EQUAL__", "=");
}
