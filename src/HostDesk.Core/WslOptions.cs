namespace HostDesk.Core;

// Empty distribution/user follow the Windows and distro defaults respectively.
public sealed record WslOptions(string Distribution = "", string User = "", string Directory = "~")
{
    public static bool ValidDistribution(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 256 && name == name.Trim() &&
        name[0] != '-' && !name.Any(c => char.IsControl(c) || c is '"' or '/' or '\\');

    public void Validate()
    {
        if (Distribution != "" && !ValidDistribution(Distribution) ||
            User == null || User.Length > 128 || User.StartsWith('-') ||
            User.Any(c => !char.IsAsciiLetterOrDigit(c) && !"_.-$".Contains(c)) ||
            Directory == null || Directory.Length > 1024 ||
            Directory != "~" && !Directory.StartsWith('/') ||
            Directory.Any(c => char.IsControl(c) || c is '"' or '\\'))
            throw new InvalidDataException();
    }

    public string[] Arguments()
    {
        Validate();
        List<string> args = [];
        if (Distribution.Length > 0) args.AddRange(["--distribution", Distribution]);
        if (User.Length > 0) args.AddRange(["--user", User]);
        args.AddRange(["--cd", Directory]);
        return args.ToArray();
    }
}

public sealed record WslCatalog(bool Available, string[] Names, string DefaultName)
{
    public WslOptions Resolve(WslOptions options)
    {
        options.Validate();
        if (!Available) throw new IOException("noWsl");
        if (Names.Length == 0) throw new IOException("noDistro");
        var requested = options.Distribution == "" ? DefaultName : options.Distribution;
        var name = Names.FirstOrDefault(n => n.Equals(requested,StringComparison.OrdinalIgnoreCase));
        if (name == null || !WslOptions.ValidDistribution(name)) throw new IOException("missingDistro");
        return options with { Distribution = name };
    }
}
