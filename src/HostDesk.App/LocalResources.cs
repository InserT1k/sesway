using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace HostDesk.App;

// Use native counters on the local machine. No PowerShell process or privileged access.
internal static class LocalResources
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Memory { public uint Size,Load; public ulong Total,Free,Page,FreePage,Virtual,FreeVirtual,Extended; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Session { public int Id; public IntPtr Station; public int State; }

    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out ulong idle,out ulong kernel,out ulong user);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref Memory memory);
    [DllImport("wtsapi32.dll")] private static extern bool WTSEnumerateSessionsW(IntPtr server,int reserved,int version,out IntPtr sessions,out int count);
    [DllImport("wtsapi32.dll")] private static extern bool WTSQuerySessionInformationW(IntPtr server,int id,int type,out IntPtr text,out int bytes);
    [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(IntPtr data);

    public static async Task<string> Read()
    {
        var output = new StringBuilder();
        void Cpu()
        {
            if (GetSystemTimes(out var idle,out var kernel,out var user)) output.AppendLine($"cpu {kernel + user} {idle}");
        }
        Cpu();
        var memory = new Memory { Size = (uint)Marshal.SizeOf<Memory>() };
        if (GlobalMemoryStatusEx(ref memory)) output.AppendLine($"mem {memory.Total/1024} {memory.Free/1024}");
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady || drive.TotalSize == 0) continue;
                var used = drive.TotalSize - drive.TotalFreeSpace;
                output.AppendLine($"disk {drive.TotalSize/1024} {used/1024} {Math.Round(100d*used/drive.TotalSize)}% {drive.Name}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        if (WTSEnumerateSessionsW(0,0,1,out var ptr,out var count))
        {
            try
            {
                for (int i = 0; i < count; i++)
                {
                    var session = Marshal.PtrToStructure<Session>(ptr + i * Marshal.SizeOf<Session>());
                    if (!WTSQuerySessionInformationW(0,session.Id,5,out var value,out _)) continue;
                    try
                    {
                        var name = Marshal.PtrToStringUni(value);
                        if (!string.IsNullOrEmpty(name))
                            output.AppendLine($"user {name} · {Marshal.PtrToStringUni(session.Station)} · ID {session.Id} · {(session.State == 0 ? "Active" : "Disconnected")}");
                    }
                    finally { WTSFreeMemory(value); }
                }
            }
            finally { WTSFreeMemory(ptr); }
        }
        await Task.Delay(300);
        Cpu();
        return output.ToString();
    }
}
