using System.Text.RegularExpressions;

namespace Sesway.Core;

public static class SafeName
{
    // The closest name this system accepts. Linux servers allow names Windows does not, such as "a:b".
    public static string Clean(string name)
    {
        if (Valid(name)) return name;
        var clean = new string([.. name.Select(c => Valid("a"+c+"a") ? c : '_')]).TrimEnd('.',' ');
        if (!Valid(clean)) clean = "_" + clean;
        return Valid(clean) ? clean : "_";
    }

    // "report.txt" becomes "report (1).txt".
    public static string Numbered(string name,int number)
    {
        var suffix = $" ({number})";
        var extension = Path.GetExtension(name);
        if (extension.Length == name.Length || extension.Length > 20) extension = "";
        var stem = name[..(name.Length-extension.Length)];
        return stem[..Math.Min(stem.Length,255-suffix.Length-extension.Length)] + suffix + extension;
    }

    // Documents, pictures and media the system's own app may open straight from a server.
    // Nothing here runs code: no programs, scripts, shortcuts, web pages or files with macros.
    private static readonly HashSet<string> Passive = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png",".jpg",".jpeg",".gif",".webp",".bmp",".tif",".tiff",".pdf",".mp3",".ogg",".wav",".flac",
        ".mp4",".mkv",".webm",".avi",".mov",".docx",".xlsx",".pptx",".odt",".ods",".odp"
    };
    public static bool Openable(string name) => Valid(name) && Passive.Contains(Path.GetExtension(name));

    public static bool Valid(string? name) =>
        name is { Length: > 0 and <= 255 } && !name.EndsWith('.') && !name.EndsWith(' ')
        && !name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) || c is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069')
        && !Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
