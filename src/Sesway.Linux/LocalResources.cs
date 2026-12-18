using System.Text;

namespace Sesway.Linux;

// Local machine counters for the dashboard, read from /proc like `top` and `free` do.
// Output format is the one the shared interface parses: cpu, mem, disk and user lines.
internal static class LocalResources
{
    private static string? Cpu()
    {
        var line = File.ReadLines("/proc/stat").FirstOrDefault(l => l.StartsWith("cpu ",StringComparison.Ordinal));
        if (line == null) return null;
        var values = line.Split(' ',StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(ulong.Parse).ToArray();
        if (values.Length < 5) return null;
        var idle = values[3] + values[4];
        var total = values.Take(8).Aggregate(0UL,(a,b) => a + b);
        return $"cpu {total - idle} {idle}";
    }

    public static async Task<string> Read()
    {
        var output = new StringBuilder();
        if (Cpu() is { } first) output.AppendLine(first);
        var memory = File.ReadLines("/proc/meminfo").Select(l => l.Split(':',2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0],p => ulong.TryParse(p[1].Trim().Split(' ')[0],out var kb) ? kb : 0);
        if (memory.TryGetValue("MemTotal",out var total) && memory.TryGetValue("MemAvailable",out var available))
            output.AppendLine($"mem {total} {available}");
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady || drive.TotalSize == 0) continue;
                if (drive.Name.StartsWith("/snap/",StringComparison.Ordinal) || drive.Name.StartsWith("/boot/",StringComparison.Ordinal)) continue;
                var used = drive.TotalSize - drive.TotalFreeSpace;
                output.AppendLine($"disk {drive.TotalSize/1024} {used/1024} {Math.Round(100d*used/drive.TotalSize)}% {drive.Name}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        await Task.Delay(300);
        if (Cpu() is { } second) output.AppendLine(second);
        return output.ToString();
    }
}
