namespace Sesway.Mac;

// ~/Library/Application Support/Sesway holds the workspace (the Windows "Roaming" folder);
// its Local subfolder holds the password safe, keys, journal and temporary RDP files
// (the Windows "Local" folder). Both are created private to the user.
internal static class MacFolders
{
    public static string Private(string folder)
    {
        Directory.CreateDirectory(folder,UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.SetUnixFileMode(folder,UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return folder;
    }

    private static readonly Lazy<string> roaming = new(() =>
        Private(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Library","Application Support","Sesway")));
    private static readonly Lazy<string> local = new(() => Private(Path.Combine(roaming.Value,"Local")));
    public static string Roaming => roaming.Value;
    public static string Local => local.Value;
}
