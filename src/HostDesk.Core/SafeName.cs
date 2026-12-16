using System.Text.RegularExpressions;

namespace HostDesk.Core;

public static class SafeName
{
    public static bool Valid(string? name) =>
        name is { Length: > 0 and <= 255 } && !name.EndsWith('.') && !name.EndsWith(' ')
        && !name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) || c is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069')
        && !Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
