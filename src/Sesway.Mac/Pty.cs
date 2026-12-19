using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Sesway.Core;
using Sesway.Ssh;

namespace Sesway.Mac;

// Local terminal on a pseudo-terminal: the counterpart of ConPty on Windows.
// The child is started with posix_spawn, never fork(), because forking a .NET process is unsafe.
// On Linux, opening the terminal after setsid() makes it the controlling terminal. macOS does
// not do that: it needs ioctl(TIOCSCTTY) in the child, which posix_spawn cannot do. So Sesway
// starts itself once more as a tiny helper (see PtyChild) that claims the terminal and then
// replaces itself with the shell through execve.
internal sealed class Pty : ITerminal
{
    private readonly FileStream master;
    private readonly FileStream writer;
    private readonly int descriptor;
    private readonly int pid;
    private readonly object gate = new();
    private bool closed;
    public string Algorithms { get; }
    public RemoteFiles? Files => null;

    private readonly TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // Exit status of the child as returned by waitpid; 0 means a normal exit with code 0.
    public Task<int> Exited => exited.Task;

    // Apps started from Finder get only /usr/bin:/bin:/usr/sbin:/sbin. Homebrew and the
    // PowerShell installer put their tools in these folders.
    private static readonly string[] Extra = ["/opt/homebrew/bin","/usr/local/bin","/usr/local/microsoft/powershell/7"];

    public static Pty Shell(Profile profile, uint columns, uint rows)
    {
        profile.Validate();
        var options = profile.PowerShell ?? throw new NotSupportedException();
        var home = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        var folder = options.Folder.Length == 0 ? home : options.Folder;
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder)) throw new InvalidDataException();
        if (options.Shell == "system" && !options.Remote)
        {
            // The user's login shell (zsh by default on macOS), as Terminal starts it.
            var own = UserShell();
            return new Pty(own,[own,"-l"],folder,columns,rows);
        }
        var shell = Find(options.Shell == "powershell" ? ["powershell","pwsh"] : ["pwsh","powershell"])
            ?? throw new FileNotFoundException(null,"pwsh.exe");
        return new Pty(shell,[shell, .. options.Arguments(profile)],folder,columns,rows);
    }

    public Pty(string program, string[] args, string folder, uint columns, uint rows)
    {
        Algorithms = Path.GetFileName(program);
        descriptor = posix_openpt(ReadWrite | NoControllingTerminal);
        if (descriptor < 0) throw new IOException("pty");
        master = new FileStream(new SafeFileHandle(descriptor,true),FileAccess.Read,1);
        int copy = -1;
        try
        {
            Variadic.Fcntl(descriptor,SetDescriptorFlags,CloseOnExecFlag);
            copy = dup(descriptor);
            if (copy < 0) throw new IOException("pty");
            Variadic.Fcntl(copy,SetDescriptorFlags,CloseOnExecFlag);
        }
        catch
        {
            master.Dispose();
            throw;
        }
        // Reads block on their own thread, so writes go through a second descriptor.
        writer = new FileStream(new SafeFileHandle(copy,true),FileAccess.Write,1);
        try
        {
            if (grantpt(descriptor) != 0 || unlockpt(descriptor) != 0) throw new IOException("pty");
            var name = new byte[256];
            if (ptsname_r(descriptor,name,(nuint)name.Length) != 0) throw new IOException("pty");
            var slave = Encoding.UTF8.GetString(name,0,Array.IndexOf(name,(byte)0));
            Resize(columns,rows);
            var self = System.Environment.ProcessPath ?? throw new IOException("pty");
            pid = Spawn(self,[self,PtyChild.Argument,program, .. args],Environment(),folder,slave);
            var child = pid;
            // Reap the child ourselves: the runtime only waits for processes started by Process.
            new Thread(() =>
            {
                int result, status;
                while ((result = waitpid(child,out status,0)) < 0 && Marshal.GetLastPInvokeError() == Interrupted) { }
                exited.TrySetResult(result < 0 ? -1 : status);
            }) { IsBackground = true, Name = "pty wait" }.Start();
        }
        catch
        {
            master.Dispose();
            writer.Dispose();
            throw;
        }
    }

    // The shell from the user's account record (System Settings > Users & Groups), which
    // apps started from Finder do not get in $SHELL. Only shells listed in /etc/shells count.
    public static string UserShell()
    {
        string? account = null;
        var entry = getpwuid(getuid());
        // struct passwd on 64-bit macOS: pw_shell is the ninth field, at byte 56.
        if (entry != 0) account = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(entry,56));
        var allowed = File.Exists("/etc/shells") ? File.ReadLines("/etc/shells").Select(line => line.Trim()).ToHashSet() : null;
        foreach (var candidate in new[] { account,System.Environment.GetEnvironmentVariable("SHELL"),"/bin/zsh","/bin/bash" })
            if (candidate is { Length: > 0 } && Path.IsPathFullyQualified(candidate) && File.Exists(candidate)
                && (allowed == null || allowed.Contains(candidate)))
                return candidate;
        return "/bin/sh";
    }

    public static string? Find(string[] names)
    {
        foreach (var name in names)
        foreach (var folder in SearchPath())
        {
            var candidate = Path.Combine(folder,name);
            if (File.Exists(candidate) && (File.GetUnixFileMode(candidate) & UnixFileMode.UserExecute) != 0) return candidate;
        }
        return null;
    }

    private static IEnumerable<string> SearchPath() =>
        (System.Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin:/bin:/usr/sbin:/sbin").Split(':').Concat(Extra)
            .Where(folder => folder.Length > 0 && Path.IsPathFullyQualified(folder)).Distinct();

    private static string[] Environment()
    {
        var values = new Dictionary<string,string>();
        foreach (System.Collections.DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
            if (entry.Key is string key && entry.Value is string value) values[key] = value;
        values["TERM"] = "xterm-256color";
        values["COLORTERM"] = "truecolor";
        values["TERM_PROGRAM"] = "Sesway";
        values["PATH"] = string.Join(':',SearchPath());
        if (!values.ContainsKey("LANG")) values["LANG"] = "en_US.UTF-8";
        // .NET hosting variables of this process must not leak into the user's shell.
        foreach (var key in values.Keys.Where(PtyChild.Hosting).ToArray()) values.Remove(key);
        return [.. values.Select(pair => pair.Key + "=" + pair.Value)];
    }

    private static int Spawn(string path, string[] args, string[] environment, string folder, string slave)
    {
        var actions = Marshal.AllocHGlobal(256);
        var attributes = Marshal.AllocHGlobal(256);
        var signals = Marshal.AllocHGlobal(64);
        var empty = Marshal.AllocHGlobal(64);
        var strings = new List<nint>();
        nint Text(string value) { var p = Marshal.StringToCoTaskMemUTF8(value); strings.Add(p); return p; }
        try
        {
            Check(posix_spawn_file_actions_init(actions));
            Check(posix_spawnattr_init(attributes));
            try
            {
                Check(posix_spawn_file_actions_addopen(actions,0,slave,ReadWrite,0));
                Check(posix_spawn_file_actions_adddup2(actions,0,1));
                Check(posix_spawn_file_actions_adddup2(actions,0,2));
                Check(posix_spawn_file_actions_addchdir_np(actions,folder));
                Check(sigfillset(signals));
                Check(sigemptyset(empty));
                Check(posix_spawnattr_setsigdefault(attributes,signals));
                Check(posix_spawnattr_setsigmask(attributes,empty));
                // New session, and every descriptor of Sesway closed except 0, 1 and 2.
                Check(posix_spawnattr_setflags(attributes,SetSignalDefault | SetSignalMask | SetSession | CloseByDefault));
                var argv = args.Select(Text).Append(0).ToArray();
                var envp = environment.Select(Text).Append(0).ToArray();
                Check(posix_spawn(out var child,path,actions,attributes,argv,envp));
                return child;
            }
            finally
            {
                posix_spawn_file_actions_destroy(actions);
                posix_spawnattr_destroy(attributes);
            }
        }
        finally
        {
            foreach (var p in strings) Marshal.FreeCoTaskMem(p);
            Marshal.FreeHGlobal(actions);
            Marshal.FreeHGlobal(attributes);
            Marshal.FreeHGlobal(signals);
            Marshal.FreeHGlobal(empty);
        }
    }

    private static void Check(int result)
    {
        if (result != 0) throw new IOException("pty");
    }

    public void Resize(uint columns, uint rows)
    {
        var size = new WindowSize { Rows = (ushort)Math.Clamp(rows,1,500), Columns = (ushort)Math.Clamp(columns,2,1000) };
        lock (gate)
            if (!closed) Variadic.Ioctl(descriptor,SetWindowSize,ref size);
    }

    public void Write(string text)
    {
        lock (gate)
        {
            if (closed) return;
            writer.Write(Encoding.UTF8.GetBytes(text));
            writer.Flush();
        }
    }

    public async Task Read(Func<byte[], Task> receive, CancellationToken token)
    {
        using var registration = token.Register(() => Task.Run(Dispose));
        var buffer = new byte[32768];
        while (!token.IsCancellationRequested)
        {
            int count;
            // The master returns EIO (or 0) once the shell and everything it started have exited.
            try { count = await Task.Run(() => master.Read(buffer),CancellationToken.None); }
            catch (IOException) { break; }
            catch (ObjectDisposedException) { break; }
            if (count == 0) break;
            await receive(buffer[..count]);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
        }
        if (pid > 0) kill(pid,Hangup);
        writer.Dispose();
        master.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowSize { public ushort Rows, Columns, Width, Height; }

    private const int Interrupted = 4;
    // <fcntl.h>, <spawn.h> and <sys/ttycom.h> values on macOS.
    private const int ReadWrite = 2, NoControllingTerminal = 0x20000, Hangup = 1;
    private const int SetDescriptorFlags = 2, CloseOnExecFlag = 1;
    private const short SetSignalDefault = 0x04, SetSignalMask = 0x08, SetSession = 0x400, CloseByDefault = 0x4000;
    private const ulong SetWindowSize = 0x80087467;
    private const string C = "/usr/lib/libSystem.B.dylib";
    [DllImport(C, SetLastError = true)] private static extern int posix_openpt(int flags);
    [DllImport(C)] private static extern int grantpt(int fd);
    [DllImport(C)] private static extern int unlockpt(int fd);
    [DllImport(C)] private static extern int ptsname_r(int fd, byte[] buffer, nuint length);
    [DllImport(C)] private static extern int dup(int fd);
    [DllImport(C)] private static extern uint getuid();
    [DllImport(C)] private static extern nint getpwuid(uint uid);
    [DllImport(C)] private static extern int kill(int pid, int signal);
    [DllImport(C, SetLastError = true)] private static extern int waitpid(int pid, out int status, int options);
    [DllImport(C)] private static extern int sigfillset(nint set);
    [DllImport(C)] private static extern int sigemptyset(nint set);
    [DllImport(C)] private static extern int posix_spawn_file_actions_init(nint actions);
    [DllImport(C)] private static extern int posix_spawn_file_actions_destroy(nint actions);
    [DllImport(C)] private static extern int posix_spawn_file_actions_addopen(nint actions, int fd, string path, int flags, int mode);
    [DllImport(C)] private static extern int posix_spawn_file_actions_adddup2(nint actions, int fd, int target);
    [DllImport(C)] private static extern int posix_spawn_file_actions_addchdir_np(nint actions, string path);
    [DllImport(C)] private static extern int posix_spawnattr_init(nint attributes);
    [DllImport(C)] private static extern int posix_spawnattr_destroy(nint attributes);
    [DllImport(C)] private static extern int posix_spawnattr_setflags(nint attributes, short flags);
    [DllImport(C)] private static extern int posix_spawnattr_setsigdefault(nint attributes, nint set);
    [DllImport(C)] private static extern int posix_spawnattr_setsigmask(nint attributes, nint set);
    [DllImport(C)] private static extern int posix_spawn(out int pid, string path, nint actions, nint attributes, nint[] argv, nint[] envp);
}

// ioctl and fcntl are variadic C functions. On Apple Silicon variadic arguments travel on the
// stack, not in registers, so a plain P/Invoke would pass garbage. Eight register-sized
// placeholders fill x0..x7 and push the real argument to the first stack slot, where the
// callee looks for it. Intel Macs use the normal System V convention.
internal static class Variadic
{
    private const string C = "/usr/lib/libSystem.B.dylib";
    private static readonly bool arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    public static int Ioctl(int fd, ulong request, ref Pty.WindowSize size) =>
        arm ? ioctl_arm(fd,request,0,0,0,0,0,0,ref size) : ioctl_x64(fd,request,ref size);

    public static int Ioctl(int fd, ulong request, nint value) =>
        arm ? ioctl_arm(fd,request,0,0,0,0,0,0,value) : ioctl_x64(fd,request,value);

    public static int Fcntl(int fd, int command, nint value) =>
        arm ? fcntl_arm(fd,command,0,0,0,0,0,0,value) : fcntl_x64(fd,command,value);

    [DllImport(C, EntryPoint = "ioctl")] private static extern int ioctl_x64(int fd, ulong request, ref Pty.WindowSize size);
    [DllImport(C, EntryPoint = "ioctl")] private static extern int ioctl_x64(int fd, ulong request, nint value);
    [DllImport(C, EntryPoint = "fcntl")] private static extern int fcntl_x64(int fd, int command, nint value);
    [DllImport(C, EntryPoint = "ioctl")] private static extern int ioctl_arm(int fd, ulong request, nint a, nint b, nint c, nint d, nint e, nint f, ref Pty.WindowSize size);
    [DllImport(C, EntryPoint = "ioctl")] private static extern int ioctl_arm(int fd, ulong request, nint a, nint b, nint c, nint d, nint e, nint f, nint value);
    [DllImport(C, EntryPoint = "fcntl")] private static extern int fcntl_arm(int fd, int command, nint a, nint b, nint c, nint d, nint e, nint f, nint value);
}

// Second half of the terminal start, running in the helper copy of Sesway. Nothing of the
// app is initialised here: no window, no data, no network. It makes the pseudo-terminal on
// fd 0 the controlling terminal of the new session, restores default signal handling that the
// .NET runtime changed, and execs the shell. On any failure it exits with status 127.
internal static class PtyChild
{
    public const string Argument = "--sesway-pty";

    public static bool Hosting(string key) =>
        key.StartsWith("DOTNET_",StringComparison.Ordinal) || key.StartsWith("COREHOST_",StringComparison.Ordinal);

    public static int Run(string[] args)
    {
        if (args.Length < 2 || !Path.IsPathFullyQualified(args[0])) return Fail("usage");
        if (Variadic.Ioctl(0,SetControllingTerminal,0) != 0) return Fail("TIOCSCTTY");
        for (var signal = 1; signal < 32; signal++)
            if (signal is not (9 or 17)) signal_default(signal,0);
        var empty = 0u;
        sigprocmask(SetMask,ref empty,0);
        var environment = new List<string>();
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            if (entry.Key is string key && entry.Value is string value && !Hosting(key)) environment.Add(key + "=" + value);
        var argv = args[1..].Select(Marshal.StringToCoTaskMemUTF8).Append(0).ToArray();
        var envp = environment.Select(Marshal.StringToCoTaskMemUTF8).Append(0).ToArray();
        execve(args[0],argv,envp);
        return Fail("execve");
    }

    private static int Fail(string step)
    {
        Console.Error.WriteLine("sesway: cannot start the shell (" + step + ")");
        _exit(127);
        return 127;
    }

    private const ulong SetControllingTerminal = 0x20007461;
    private const int SetMask = 3;
    private const string C = "/usr/lib/libSystem.B.dylib";
    [DllImport(C, EntryPoint = "signal")] private static extern nint signal_default(int signal, nint handler);
    [DllImport(C)] private static extern int sigprocmask(int how, ref uint set, nint old);
    [DllImport(C)] private static extern int execve(string path, nint[] argv, nint[] envp);
    [DllImport(C)] private static extern void _exit(int status);
}
