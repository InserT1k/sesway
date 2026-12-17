using System.Text.Json;

namespace HostDesk.Core;

public sealed class Journal(string directory)
{
    private readonly object gate = new();
    private readonly string path = Path.Combine(directory,"events.jsonl");
    public void Write(string operation, string status, Guid? profile = null)
    {
        var line = JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, operation, status, profile },Store.Json);
        lock (gate)
        {
            Directory.CreateDirectory(directory);
            if (File.Exists(path) && new FileInfo(path).Length > 2_000_000)
                File.Move(path, path + ".1",true);
            if (File.Exists(path + ".1") && File.GetLastWriteTimeUtc(path + ".1") < DateTime.UtcNow.AddDays(-30))
                File.Delete(path + ".1");
            File.AppendAllText(path,line + "\n");
        }
    }

    public string[] Recent()
    {
        lock (gate)
        {
            if (!File.Exists(path)) return [];
            if (new FileInfo(path).Length > 3_000_000) throw new InvalidDataException();
            var previous = path + ".1";
            var archive = File.Exists(previous) && new FileInfo(previous).Length <= 3_000_000
                ? File.ReadLines(previous) : [];
            return archive.Concat(File.ReadLines(path)).Where(line => line.Length <= 4096)
                .TakeLast(1000).Reverse().ToArray();
        }
    }
}
