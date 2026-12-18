using System.IO;

namespace Sesway.App;

// The app was called HostDesk before 0.11. Its per-user folders are moved to the new
// name on first start, so profiles, the password safe, keys and trust stay in place.
// DPAPI here uses no path-bound entropy, so moved files decrypt as before.
internal static class AppFolders
{
    public const string Name = "Sesway";
    public const string LegacyName = "HostDesk";

    private static readonly Lazy<string> local = new(() => Resolve(Environment.SpecialFolder.LocalApplicationData));
    private static readonly Lazy<string> roaming = new(() => Resolve(Environment.SpecialFolder.ApplicationData));

    public static string Local => local.Value;
    public static string Roaming => roaming.Value;

    private static string Resolve(Environment.SpecialFolder root)
    {
        var parent = Environment.GetFolderPath(root);
        var current = Path.Combine(parent, Name);
        var legacy = Path.Combine(parent, LegacyName);
        if (Directory.Exists(current) || !Directory.Exists(legacy)) return current;
        try
        {
            Directory.Move(legacy, current);
            return current;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A running HostDesk or a locked file blocks the move: keep using the old folder
            // so nothing is lost, and try again on the next start.
            return legacy;
        }
    }
}
