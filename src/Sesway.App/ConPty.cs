using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Sesway.Core;
using Sesway.Ssh;
using Microsoft.Win32.SafeHandles;

namespace Sesway.App;

internal sealed class ConPty : ITerminal
{
    private readonly FileStream input = null!;
    private readonly FileStream output = null!;
    private readonly object gate = new();
    private nint console;
    private readonly WslOptions? wsl;
    public Task<ServerResult> Execute(ServerPlan plan, CancellationToken token) =>
        WslTools.Run(wsl ?? throw new NotSupportedException(),plan,token);
    public string Algorithms { get; }
    public RemoteFiles? Files => null;

    public ConPty(Profile profile, uint columns, uint rows)
    {
        profile.Validate();
        wsl = profile.Wsl;
        string path, folder;
        string[] args;
        if (wsl != null)
        {
            path = Path.Combine(Environment.SystemDirectory,"wsl.exe");
            if (!File.Exists(path)) throw new IOException("noWsl");
            folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            args = wsl.Arguments();
        }
        else
        {
            var options = profile.PowerShell!;
            var modern = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe");
            var classic = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            path = options.Shell == "powershell" || options.Shell is "auto" or "system" && !File.Exists(modern) ? classic : modern;
            if (!File.Exists(path)) throw new FileNotFoundException(null, "pwsh.exe");
            folder = options.Folder.Length == 0 ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : options.Folder;
            args = options.Arguments(profile);
        }
        Algorithms = Path.GetFileName(path);
        if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\") || !Directory.Exists(folder))
            throw new InvalidDataException();
        var command = new StringBuilder($"\"{path}\" " + string.Join(' ', args.Select(arg => $"\"{arg}\"")));
        try
        {
            Check(CreatePipe(out var reader, out var writer, 0, 0));
            using var childInput = reader;
            input = new FileStream(writer, FileAccess.Write);
            Check(CreatePipe(out reader, out writer, 0, 0));
            using var childOutput = writer;
            output = new FileStream(reader, FileAccess.Read);
            Marshal.ThrowExceptionForHR(CreatePseudoConsole(Size(columns, rows), childInput, childOutput, 0, out console));
            Start(path, command, folder);
        }
        catch { Dispose(); throw; }
    }

    private static void Check(bool success)
    {
        if (!success) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private void Start(string path, StringBuilder command, string folder)
    {
        nuint size = 0;
        InitializeProcThreadAttributeList(0, 1, 0, ref size);
        if (size == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        var list = Marshal.AllocHGlobal(checked((int)size));
        try
        {
            Check(InitializeProcThreadAttributeList(list, 1, 0, ref size));
            try
            {
                const int pseudoConsole = 0x00020016;
                Check(UpdateProcThreadAttribute(list, 0, pseudoConsole, console, IntPtr.Size, 0, 0));
                var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Attributes = list };
                const int extendedStartup = 0x00080000;
                Check(CreateProcessW(path,command,0,0,false,extendedStartup,0,folder,ref startup,out var process));
                CloseHandle(process.Thread);
                CloseHandle(process.Process);
            }
            finally { DeleteProcThreadAttributeList(list); }
        }
        finally { Marshal.FreeHGlobal(list); }
    }

    // COORD is passed by value as two consecutive signed 16-bit integers.
    private static int Size(uint columns, uint rows) =>
        (int)(Math.Clamp(columns, 2, 1000) | Math.Clamp(rows, 1, 500) << 16);

    public void Resize(uint columns, uint rows)
    {
        lock (gate)
            if (console != 0) Marshal.ThrowExceptionForHR(ResizePseudoConsole(console, Size(columns, rows)));
    }

    public void Write(string text)
    {
        input.Write(Encoding.UTF8.GetBytes(text));
        input.Flush();
    }

    public async Task Read(Func<byte[], Task> receive, CancellationToken token)
    {
        using var registration = token.Register(() => Task.Run(Dispose));
        var buffer = new byte[32768];
        int count;
        while (!token.IsCancellationRequested && (count = output.Read(buffer)) != 0)
            await receive(buffer[..count]);
    }

    public void Dispose()
    {
        nint handle;
        lock (gate) { handle = console; console = 0; }
        input?.Dispose();
        output?.Dispose();
        if (handle != 0) ClosePseudoConsole(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, ReservedSize;
        public nint ReservedBytes, Input, Output, Error, Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public nint Process, Thread;
        public int ProcessId, ThreadId;
    }

    private const string Kernel = "kernel32.dll";
    [DllImport(Kernel, SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle reader, out SafeFileHandle writer, nint security, int capacity);
    [DllImport(Kernel)]
    private static extern int CreatePseudoConsole(int size, SafeFileHandle input, SafeFileHandle output, int flags, out nint console);
    [DllImport(Kernel)]
    private static extern int ResizePseudoConsole(nint handle, int size);
    [DllImport(Kernel)]
    private static extern void ClosePseudoConsole(nint handle);
    [DllImport(Kernel, SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nuint size);
    [DllImport(Kernel, SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(nint list, int flags, nint attribute, nint value, int size, nint previous, nint returned);
    [DllImport(Kernel)]
    private static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport(Kernel, SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateProcessW(string app, StringBuilder command, nint processAttributes, nint threadAttributes,
        bool inherit, int flags, nint environment, string directory, ref StartupInfo startup, out ProcessInfo process);
    [DllImport(Kernel)]
    private static extern bool CloseHandle(nint handle);
}
