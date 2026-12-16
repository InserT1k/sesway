using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace HostDesk.Core;

public static class OpenSshFiles
{
    public static string Expand(string path)
    {
        var root = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new StringBuilder();
        void Visit(string file, int depth)
        {
            if (depth > 8 || seen.Count >= 64 || !seen.Add(file)) throw new InvalidDataException();
            foreach (var line in ProfileExchange.Read(file).Split('\n'))
            {
                if (result.Length + line.Length > 1048576) throw new InvalidDataException();
                var text = line.Trim();
                if (!text.StartsWith("Include ",StringComparison.OrdinalIgnoreCase) &&
                    !text.StartsWith("Include\t",StringComparison.OrdinalIgnoreCase))
                {
                    result.AppendLine(line);
                    continue;
                }
                var pattern = text[8..].Trim().Trim('"').Replace('\\','/');
                if (pattern.StartsWith("~/.ssh/")) pattern = pattern[7..];
                var parts = pattern.Split('/');
                var directory = root;
                bool allowed = !Path.IsPathRooted(pattern) && !pattern.Contains(':') &&
                    parts.All(p => p is not ("" or "." or ".."));
                if (allowed)
                {
                    foreach (var part in parts[..^1])
                    {
                        directory = Path.Combine(directory,part);
                        if (!Directory.Exists(directory) || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                        {
                            allowed = false;
                            break;
                        }
                    }
                }
                var matches = allowed ? Directory.EnumerateFiles(directory,parts[^1])
                    .Where(p => !File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                    .Take(65).Order(StringComparer.Ordinal).ToArray() : [];
                if (matches.Length == 0) result.AppendLine(line);
                foreach (var match in matches) Visit(match,depth+1);
            }
        }
        Visit(Path.GetFullPath(path),0);
        return result.ToString();
    }

    public static Dictionary<string,HostKey> KnownHosts(string text, Dictionary<string,HostKey> existing)
    {
        var keys = new Dictionary<string,HostKey>(existing);
        foreach (var line in text.Split('\n'))
        {
            var fields = line.Split([' ','\t','\r'],StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 3 || fields[2].Length > 16384 || fields[0][0] is '@' or '#' or '|') continue;
            if (fields[1] is not ("ssh-ed25519" or "ssh-rsa" or "ecdsa-sha2-nistp256" or "ecdsa-sha2-nistp384" or "ecdsa-sha2-nistp521")) continue;
            byte[] blob;
            try { blob = Convert.FromBase64String(fields[2]); }
            catch (FormatException) { continue; }
            if (blob.Length < 32 || BinaryPrimitives.ReadInt32BigEndian(blob) != fields[1].Length
                || !blob.AsSpan(4).StartsWith(Encoding.ASCII.GetBytes(fields[1]))) continue;
            var sha = "SHA256:" + Convert.ToBase64String(SHA256.HashData(blob)).TrimEnd('=');
            var md5 = BitConverter.ToString(MD5.HashData(blob)).Replace('-',':').ToLowerInvariant();
            foreach (var candidate in fields[0].Split(','))
            {
                var host = candidate;
                var port = 22;
                if (candidate.StartsWith('['))
                {
                    var split = candidate.IndexOf("]:",StringComparison.Ordinal);
                    if (split < 2 || !int.TryParse(candidate[(split+2)..],out port) || port is < 1 or > 65535) continue;
                    host = candidate[1..split];
                }
                if (Uri.CheckHostName(host) == UriHostNameType.Unknown) continue;
                keys.TryAdd($"{host.ToLowerInvariant()}:{port}",new(fields[1],sha,md5,DateTimeOffset.UtcNow));
                if (keys.Count > 10000) throw new InvalidDataException();
            }
        }
        return keys;
    }
}
