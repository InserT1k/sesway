using System.IO;
using Microsoft.Win32;
using Sesway.Core;

namespace Sesway.App;

// The MSI writes the language picked during installation to HKLM\Software\Sesway\Language
// ("auto", "uk" or "en"). Each user keeps the last value applied to their workspace, so a
// new explicit choice in the installer switches the language once and Settings wins after.
internal static class InstallerLanguage
{
    private const string Applied = "installer-language";

    public static string? Read()
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = root.OpenSubKey(@"Software\Sesway");
            return key?.GetValue("Language") as string is { } value ? value.Trim().ToLowerInvariant() : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    public static string? LastApplied(string local)
    {
        try { return File.ReadAllText(Path.Combine(local, Applied)).Trim(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void Remember(string local, string? installer)
    {
        if (installer == null || installer == LastApplied(local)) return;
        try { File.WriteAllText(Path.Combine(local, Applied), installer); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
