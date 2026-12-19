using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Sesway.Core;
using Sesway.Ssh;

namespace Sesway.Linux;

// Local terminal on a Unix pseudo-terminal: the counterpart of ConPty on Windows.
// The child is started with posix_spawn, never fork(), because forking a .NET process is unsafe.
// POSIX_SPAWN_SETSID makes it a session leader before the file actions run, so opening the
// slave side as fd 0 gives it the terminal as its controlling terminal (Linux semantics).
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

    public static Pty Shell(Profile profile, uint columns, uint rows)
    {
        profile.Validate();
        var options = profile.PowerShell ?? throw new NotSupportedException();
        var home = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        var folder = options.Folder.Length == 0 ? home : options.Folder;
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder)) throw new InvalidDataException();
        if (options.Shell == "system" && !options.Remote)
        {
            // The user's login shell, as a terminal emulator would start it.
            var own = UserShell();
            return new Pty(own,[own,"-l"],folder,columns,rows);
        }
        var shell = Find(options.Shell == "powershell" ? ["powershell","pwsh"] : ["pwsh","powershell"])
            ?? throw new FileNotFoundException(null,"pwsh.exe");
        return new Pty(shell,[shell, .. options.Arguments(profile)],folder,columns,rows);
    }

    public Pty(string shell, string[] args, string folder, uint columns, uint rows)
    {
        Algorithms = Path.GetFileName(shell);
        descriptor = posix_openpt(ReadWrite | NoControllingTerminal | CloseOnExec);
        if (descriptor < 0) throw new IOException("pty");
        master = new FileStream(new SafeFileHandle(descriptor,true),FileAccess.Read,1);
        // Reads block on their own thread, so writes go through a second descriptor.
        var copy = fcntl(descriptor,DuplicateCloseOnExec,0);
        if (copy < 0)
        {
            master.Dispose();
            throw new IOException("pty");
        }
        writer = new FileStream(new SafeFileHandle(copy,true),FileAccess.Write,1);
        try
        {
            if (grantpt(descriptor) != 0 || unlockpt(descriptor) != 0) throw new IOException("pty");
            var name = new byte[256];
            if (ptsname_r(descriptor,name,(nuint)name.Length) != 0) throw new IOException("pty");
            var slave = Encoding.UTF8.GetString(name,0,Array.IndexOf(name,(byte)0));
            Resize(columns,rows);
            pid = Spawn(shell,args,Environment(),folder,slave);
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

    private static string UserShell()
    {
        var value = System.Environment.GetEnvironmentVariable("SHELL");
        foreach (var candidate in new[] { value,"/bin/bash","/bin/sh" })
            if (candidate is { Length: > 0 } && Path.IsPathFullyQualified(candidate) && File.Exists(candidate)
                && (!File.Exists("/etc/shells") || File.ReadLines("/etc/shells").Any(line => line.Trim() == candidate)))
                return candidate;
        return "/bin/sh";
    }

    public static string? Find(string[] names)
    {
        var path = System.Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin:/bin";
        foreach (var name in names)
        foreach (var folder in path.Split(':').Append("/opt/microsoft/powershell/7"))
        {
            if (folder.Length == 0 || !Path.IsPathFullyQualified(folder)) continue;
            var candidate = Path.Combine(folder,name);
            if (File.Exists(candidate) && (File.GetUnixFileMode(candidate) & UnixFileMode.UserExecute) != 0) return candidate;
        }
        return null;
    }

    private static string[] Environment()
    {
        var values = new Dictionary<string,string>();
        foreach (System.Collections.DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
            if (entry.Key is string key && entry.Value is string value) values[key] = value;
        values["TERM"] = "xterm-256color";
        values["COLORTERM"] = "truecolor";
        values["TERM_PROGRAM"] = "Sesway";
        // .NET hosting variables of this process must not leak into the user's shell.
        foreach (var key in values.Keys.Where(k => k.StartsWith("DOTNET_",StringComparison.Ordinal) || k.StartsWith("COREHOST_",StringComparison.Ordinal)).ToArray())
            values.Remove(key);
        return [.. values.Select(pair => pair.Key + "=" + pair.Value)];
    }

    private static int Spawn(string path, string[] args, string[] environment, string folder, string slave)
    {
        var actions = Marshal.AllocHGlobal(1024);
        var attributes = Marshal.AllocHGlobal(1024);
        var signals = Marshal.AllocHGlobal(256);
        var empty = Marshal.AllocHGlobal(256);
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
                // .NET ignores SIGPIPE and may block signals; a shell must start with defaults.
                Check(sigfillset(signals));
                Check(sigemptyset(empty));
                Check(posix_spawnattr_setsigdefault(attributes,signals));
                Check(posix_spawnattr_setsigmask(attributes,empty));
                Check(posix_spawnattr_setflags(attributes,SetSignalDefault | SetSignalMask | SetSession));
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
            if (!closed) ioctl(descriptor,SetWindowSize,ref size);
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
            // The master returns EIO once the shell and everything it started have exited.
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
    private struct WindowSize { public ushort Rows, Columns, Width, Height; }

    private const int Interrupted = 4;
    private const int ReadWrite = 2, NoControllingTerminal = 0x100, CloseOnExec = 0x80000, Hangup = 1;
    private const short SetSignalDefault = 0x04, SetSignalMask = 0x08, SetSession = 0x80;
    private const ulong SetWindowSize = 0x5414;
    private const int DuplicateCloseOnExec = 1030;
    private const string C = "libc";
    [DllImport(C, SetLastError = true)] private static extern int posix_openpt(int flags);
    [DllImport(C)] private static extern int grantpt(int fd);
    [DllImport(C)] private static extern int unlockpt(int fd);
    [DllImport(C)] private static extern int ptsname_r(int fd, byte[] buffer, nuint length);
    [DllImport(C)] private static extern int ioctl(int fd, ulong request, ref WindowSize size);
    [DllImport(C)] private static extern int fcntl(int fd, int command, int argument);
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
