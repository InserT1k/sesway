using System.Security.Cryptography;
using System.Text;
using Sesway.Core;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Sesway.Ssh;

public sealed class UntrustedHostException : Exception;
public sealed partial class Session : ITerminal
{
    private readonly SshClient ssh;
    private readonly SftpClient sftp;
    private ShellStream shell = null!;
    private int disposed;
    public string HostPin { get; private set; } = "";
    public string Algorithms => $"{ssh.ConnectionInfo.CurrentHostKeyAlgorithm} · {ssh.ConnectionInfo.CurrentClientEncryption}";
    public RemoteFiles? Files { get; private set; }

    private static ConnectionInfo Configure(Profile profile, AuthenticationMethod auth)
    {
        var info = new ConnectionInfo(profile.Host, profile.Port, profile.User, auth)
        {
            Timeout = TimeSpan.FromSeconds(profile.Timeout)
        };
        if (profile.Legacy) return info;
        static void Filter<T>(IDictionary<string, T> items)
        {
            foreach (var name in items.Keys.ToArray())
                if (name is "ssh-rsa" or "ssh-dss" || name.Contains("sha1") || name.Contains("md5")
                    || name.Contains("cbc") || name.StartsWith("ssh-rsa-cert") || name.Contains("3des"))
                    items.Remove(name);
        }
        Filter(info.HostKeyAlgorithms);
        Filter(info.KeyExchangeAlgorithms);
        Filter(info.Encryptions);
        Filter(info.HmacAlgorithms);
        return info;
    }

    private Session(Profile profile, AuthenticationMethod auth)
    {
        var interval = profile.KeepAlive == 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(profile.KeepAlive);
        ssh = new(Configure(profile, auth)) { KeepAliveInterval = interval };
        sftp = new(Configure(profile, auth))
        {
            KeepAliveInterval = interval, OperationTimeout = TimeSpan.FromSeconds(profile.Timeout)
        };
    }

    // Run on a worker. SSH.NET raises trust challenges synchronously on the transport thread.
    public static async Task<Session> Open(Profile profile, AuthenticationMethod auth,
        Func<HostKey, bool> verify, uint columns, uint rows, CancellationToken token, Session? gateway = null,
        bool gatewayOnly = false)
    {
        profile.Validate();
        var hop = gateway?.OpenGateway(profile.Host,profile.Port);
        Session session;
        try
        {
            session = new Session(hop == null ? profile : profile with { Host="127.0.0.1",Port=hop.Value.Port },auth);
            session.closeGateway = hop?.Close;
        }
        catch { hop?.Close(); throw; }
        string? pin = null;
        bool rejected = false;
        void VerifyKey(object? sender, HostKeyEventArgs args)
        {
            args.CanTrust = false;
            var digest = "SHA256:" + Convert.ToBase64String(SHA256.HashData(args.HostKey)).TrimEnd('=');
            if (ReferenceEquals(sender, session.ssh) && pin == null)
            {
                var key = new HostKey(args.HostKeyName, digest, args.FingerPrintMD5, DateTimeOffset.UtcNow);
                if (verify(key)) pin = digest;
            }
            args.CanTrust = pin == digest;
            if (!args.CanTrust) rejected = true;
        }

        session.ssh.HostKeyReceived += VerifyKey;
        session.sftp.HostKeyReceived += VerifyKey;
        try
        {
            await session.ssh.ConnectAsync(token);
            token.ThrowIfCancellationRequested();
            if (gatewayOnly)
            {
                // A jump host only forwards TCP. It may refuse a shell or SFTP.
                session.sftp.Dispose();
                session.HostPin = pin ?? throw new UntrustedHostException();
                return session;
            }
            session.shell = session.ssh.CreateShellStream(profile.TerminalType, columns, rows, 0, 0, 32768);
            try
            {
                await session.sftp.ConnectAsync(token);
                session.Files = new RemoteFiles(session.sftp);
            }
            catch (Exception ex) when (!rejected && ex is SshException or IOException or System.Net.Sockets.SocketException)
            {
                // A shell-only host can reject the SFTP subsystem.
                session.sftp.Dispose();
            }
            token.ThrowIfCancellationRequested();
            session.HostPin = pin ?? throw new UntrustedHostException();
            return session;
        }
        catch
        {
            session.Dispose();
            if (rejected) throw new UntrustedHostException();
            throw;
        }
    }

    public async Task Read(Func<byte[], Task> receive, CancellationToken token)
    {
        var buffer = new byte[32768];
        using var registration = token.Register(() => Task.Run(Dispose));
        int count;
        while (!token.IsCancellationRequested && (count = shell.Read(buffer, 0, buffer.Length)) != 0)
            await receive(buffer[..count]);
    }

    public void Write(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        shell.Write(bytes, 0, bytes.Length);
        shell.Flush();
    }

    public Task<ServerResult> Execute(ServerPlan plan,CancellationToken token) => ServerTools.Run(ssh,plan,token);

    public async Task InstallPublicKey(string publicKey, CancellationToken token)
    {
        using var command = ssh.CreateCommand(AuthorizedKey.InstallCommand(publicKey));
        command.CommandTimeout = TimeSpan.FromSeconds(15);
        var execution = command.ExecuteAsync(token);
        await Task.WhenAll(execution,command.OutputStream.CopyToAsync(Stream.Null,token),
            command.ExtendedOutputStream.CopyToAsync(Stream.Null,token));
        if (command.ExitStatus != 0) throw new IOException("keyInstallFailed");
    }

    public void Resize(uint columns, uint rows) =>
        shell.ChangeWindowSize(Math.Clamp(columns, 2, 1000), Math.Clamp(rows, 1, 500), 0, 0);

    private readonly Dictionary<uint,ForwardedPortLocal> forwards = new();

    // Never expose listeners to the LAN or open an arbitrary third-party target.
    public (uint Local,uint Remote)[] DatabasePorts(string action,uint port)
    {
        lock (forwards)
        {
            ObjectDisposedException.ThrowIf(disposed != 0,this);
            if (action == "open")
            {
                if (port is not (5432 or 3306 or 6379) || forwards.Values.Any(p => p.Port == port))
                    throw new InvalidDataException();
                var forward = new ForwardedPortLocal("127.0.0.1",0,"127.0.0.1",port);
                try
                {
                    ssh.AddForwardedPort(forward);
                    forward.Start();
                    forwards.Add(forward.BoundPort,forward);
                }
                catch
                {
                    ssh.RemoveForwardedPort(forward);
                    forward.Dispose();
                    throw;
                }
            }
            else if (action == "close" && forwards.Remove(port,out var current))
            {
                ssh.RemoveForwardedPort(current);
                current.Dispose();
            }
            else if (action != "list") throw new InvalidDataException();
            return forwards.Values.Where(p => p.IsStarted).Select(p => (p.BoundPort,p.Port)).ToArray();
        }
    }

    public void StopForwards()
    {
        lock (forwards)
        {
            foreach (var current in forwards.Values)
            {
                try { ssh.RemoveForwardedPort(current); }
                catch (Exception) { /* The session may have already disconnected. */ }
                finally { current.Dispose(); }
            }
            forwards.Clear();
            foreach (var source in starting.Concat(podRoutes.Values).ToArray()) source.Cancel();
            podRoutes.Clear();
            foreach (var tunnel in tunnels.Values) RemoveForward(tunnel);
            tunnels.Clear();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        StopForwards();
        shell?.Dispose();
        ssh.Dispose();
        sftp.Dispose();
        closeGateway?.Invoke();
    }
}
