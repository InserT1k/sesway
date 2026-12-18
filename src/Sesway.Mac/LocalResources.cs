using System.Runtime.InteropServices;
using System.Text;

namespace Sesway.Mac;

// Local machine counters for the dashboard, read from the Mach kernel like Activity Monitor.
// Output format is the one the shared interface parses: cpu, mem and disk lines.
internal static class LocalResources
{
    private static string? Cpu()
    {
        // HOST_CPU_LOAD_INFO: ticks for user, system, idle and nice.
        var ticks = new uint[4];
        var count = 4;
        if (host_statistics(mach_host_self(),3,ticks,ref count) != 0) return null;
        ulong total = ticks[0] + (ulong)ticks[1] + ticks[2] + ticks[3];
        return $"cpu {total - ticks[2]} {ticks[2]}";
    }

    private static string? Memory()
    {
        ulong total = 0;
        var size = (nint)sizeof(ulong);
        if (sysctlbyname("hw.memsize",ref total,ref size,0,0) != 0 || total == 0) return null;
        // HOST_VM_INFO64: free, active, inactive, wired, ... purgeable at index 22, speculative at 23.
        var vm = new uint[40];
        var count = 38;
        if (host_statistics64(mach_host_self(),4,vm,ref count) != 0) return null;
        if (host_page_size(mach_host_self(),out var page) != 0) return null;
        var available = ((ulong)vm[0] + vm[2] + vm[22] + vm[23]) * page;
        return $"mem {total / 1024} {Math.Min(available,total) / 1024}";
    }

    public static async Task<string> Read()
    {
        var output = new StringBuilder();
        if (Cpu() is { } first) output.AppendLine(first);
        if (Memory() is { } memory) output.AppendLine(memory);
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                // The system volume and external disks; APFS helper volumes are left out.
                if (drive.Name != "/" && !drive.Name.StartsWith("/Volumes/",StringComparison.Ordinal)) continue;
                if (!drive.IsReady || drive.TotalSize == 0) continue;
                var used = drive.TotalSize - drive.AvailableFreeSpace;
                output.AppendLine($"disk {drive.TotalSize/1024} {used/1024} {Math.Round(100d*used/drive.TotalSize)}% {drive.Name}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        await Task.Delay(300);
        if (Cpu() is { } second) output.AppendLine(second);
        return output.ToString();
    }

    private const string C = "/usr/lib/libSystem.B.dylib";
    [DllImport(C)] private static extern uint mach_host_self();
    [DllImport(C)] private static extern int host_statistics(uint host, int flavor, [Out] uint[] info, ref int count);
    [DllImport(C)] private static extern int host_statistics64(uint host, int flavor, [Out] uint[] info, ref int count);
    [DllImport(C)] private static extern int host_page_size(uint host, out nuint size);
    [DllImport(C)] private static extern int sysctlbyname(string name, ref ulong value, ref nint size, nint newValue, nint newSize);
}
