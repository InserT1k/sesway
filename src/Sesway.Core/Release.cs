using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sesway.Core;

// The latest published release on GitHub. Only the version and the release page are used.
public sealed partial record Release(string Version, string Url)
{
    public const string Latest = "https://api.github.com/repos/InserT1k/sesway/releases/latest";
    private const string Pages = "https://github.com/InserT1k/sesway/releases/";

    public static bool IsPage(string url) =>
        url.StartsWith(Pages, StringComparison.Ordinal) && url.Length < 300 &&
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.Host == "github.com" && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        uri.AbsolutePath.StartsWith("/InserT1k/sesway/releases/", StringComparison.Ordinal) && !url.Contains("..");

    public static Release? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            bool Flag(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
            if (Flag("draft") || Flag("prerelease")) return null;
            var tag = root.TryGetProperty("tag_name", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "";
            var url = root.TryGetProperty("html_url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString()! : "";
            var match = Tag().Match(tag);
            if (!match.Success || !IsPage(url)) return null;
            return new(match.Groups[1].Value, url);
        }
        catch (JsonException) { return null; }
    }

    [GeneratedRegex(@"^v?(\d{1,4}\.\d{1,4}\.\d{1,4})$")]
    private static partial Regex Tag();
}
