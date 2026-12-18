namespace Sesway.Linux;

// XDG base directories. Config holds the workspace (the Windows "Roaming" folder),
// data holds the password safe, keys, journal and browser storage (the "Local" folder).
// Both are created private to the user.
internal static class LinuxFolders
{
    private static string Base(string variable, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var root = !string.IsNullOrEmpty(value) && Path.IsPathFullyQualified(value) ? value : Path.Combine(home,fallback);
        return Private(Path.Combine(root,"sesway"));
    }

    public static string Private(string folder)
    {
        Directory.CreateDirectory(folder,UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.SetUnixFileMode(folder,UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return folder;
    }

    private static readonly Lazy<string> config = new(() => Base("XDG_CONFIG_HOME",".config"));
    private static readonly Lazy<string> data = new(() => Base("XDG_DATA_HOME",Path.Combine(".local","share")));
    public static string Roaming => config.Value;
    public static string Local => data.Value;
}
