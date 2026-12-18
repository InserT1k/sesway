using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace HostDesk.Core;

public sealed record Safeguard(string Id,string Title);
public sealed record ControlCatalog(string Version,string Hash,List<Safeguard> Items)
{
    private const int Limit = 2097152;
    private const string HashV8 = "CB16B528CB9E3DF19496314D6C732DDC0697462DF4A9835FEB2AEF7FEAC777A1";
    private const string Address = "https://raw.githubusercontent.com/CISecurity/CISControls_OSCAL/7cff2ec50c0163ec50bc74b68ad8511f7e707cde/src/catalogs/xml/cis-controls-v8_OSCAL-1.0.xml";
    public static async Task<ControlCatalog> Read(string? path,CancellationToken token)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { MaxResponseContentBufferSize = Limit,Timeout = TimeSpan.FromSeconds(20) };
        byte[] bytes;
        if (path == null)
        {
            bytes = await client.GetByteArrayAsync(Address,token);
            if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(HashV8,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
        }
        else
        {
            using var file = File.OpenRead(path);
            if (file.Length > Limit) throw new InvalidDataException();
            bytes = new byte[file.Length];
            await file.ReadExactlyAsync(bytes,token);
        }
        return Parse(bytes);
    }

    public static ControlCatalog Parse(byte[] bytes)
    {
        if (bytes.Length > Limit) throw new InvalidDataException();
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = Limit, IgnoreProcessingInstructions = true };
        using var reader = XmlReader.Create(new MemoryStream(bytes),settings);
        XNamespace ns = "http://csrc.nist.gov/ns/oscal/1.0";
        var root = XElement.Load(reader);
        var version = root.Element(ns+"metadata")?.Element(ns+"version")?.Value.Trim();
        if (root.Name != ns+"catalog" || version is not ("8.0" or "8.1")) throw new InvalidDataException();
        List<Safeguard> items = [];
        HashSet<string> seen = [];
        foreach (var control in root.Descendants(ns+"control"))
        {
            var id = control.Attribute("id")?.Value ?? "";
            if (!Regex.IsMatch(id,@"\Acisc-([1-9]|1[0-8])(\.[1-9][0-9]?)?\z") || !seen.Add(id) || seen.Count > 300)
                throw new InvalidDataException();
            var title = Regex.Replace(control.Element(ns+"title")?.Value ?? "",@"\s+"," ").Trim();
            if (title.Length is 0 or > 512) throw new InvalidDataException();
            items.Add(new(id[5..],title));
        }
        if (items.Count == 0) throw new InvalidDataException();
        return new(version,Convert.ToHexString(SHA256.HashData(bytes)),items);
    }
}
