using System.Globalization;

namespace Sesway.Core;

// Chooses the interface language. A new workspace follows the language picked in the
// MSI installer, or the Windows display language when the installer was left on
// "automatic" (or Sesway runs from the ZIP). Ukrainian Windows gets Ukrainian, any other
// display language gets English. After the first start the choice in Settings wins,
// unless the installer is run again with a different explicit language.
public static class InterfaceLanguage
{
    public const string Automatic = "auto";

    public static bool IsSupported(string? language) => language is "uk" or "en";

    public static string FromCulture(CultureInfo culture) =>
        culture.TwoLetterISOLanguageName == "uk" ? "uk" : "en";

    public static string Initial(string? installer, CultureInfo culture) =>
        IsSupported(installer) ? installer! : FromCulture(culture);

    // The language an existing workspace should switch to because the installer was run
    // with a new explicit choice, or null to keep the language chosen in Settings.
    public static string? FromInstaller(string? installer, string? applied) =>
        IsSupported(installer) && installer != applied ? installer : null;
}
