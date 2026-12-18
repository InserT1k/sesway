using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HostDesk.Diagnostics;

public static class Bundle
{
    public static string Clean(string input, bool hideHosts)
    {
        if (input.Length > 512000) throw new InvalidDataException();
        var options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
        string Mask(string value, string pattern) => Regex.Replace(value,pattern,"[REDACTED]",options,TimeSpan.FromSeconds(2));
        var result = Mask(input,@"-----BEGIN [^\r\n]*PRIVATE KEY-----[\s\S]*?(-----END [^\r\n]*PRIVATE KEY-----|\z)");
        result = Mask(result,@"(?m)^.*(pass(word|phrase)?|pwd|secret|bearer|token|api[_-]?key|authorization|connectionstring|private.key|cookie|session[_-]?id|client[_-]?secret|x-auth|set-cookie).*?$");
        result = Mask(result,@"(?m)^.*[a-z][a-z0-9+.-]*://[^/\s@]+:[^/\s@]+@.*$");
        if (hideHosts)
        {
            result = Mask(result,@"\b([\w-]+\.)+[\w-]+\b");
            result = Mask(result,@"[\da-f]*:[\da-f:]*:[\da-f:]+");
        }
        return result;
    }

    public static async Task Save(string path, Dictionary<string,string> files, CancellationToken token)
    {
        if (files.Count is < 1 or > 10) throw new InvalidDataException();
        var temp = path + "." + Guid.NewGuid();
        try
        {
            using (var zip = ZipFile.Open(temp,ZipArchiveMode.Create))
            {
                List<object> entries = [];
                foreach (var (name,content) in files)
                {
                    if (!Regex.IsMatch(name,@"\A[a-z]{1,24}\.txt\z") || content.Length > 512000)
                        throw new InvalidDataException();
                    var bytes = Encoding.UTF8.GetBytes(content);
                    await using var entry = zip.CreateEntry(name).Open();
                    await entry.WriteAsync(bytes,token);
                    entries.Add(new { name, size = bytes.Length, sha256 = Convert.ToHexString(SHA256.HashData(bytes)) });
                }
                await using var manifest = zip.CreateEntry("manifest.json").Open();
                await JsonSerializer.SerializeAsync(manifest,new { version = 1, utc = DateTimeOffset.UtcNow, files = entries },
                    cancellationToken:token);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp,path,true);
        }
        finally { File.Delete(temp); }
    }
}
