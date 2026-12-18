using System.Security.Cryptography;
using System.Text;
using HostDesk.Core;

namespace HostDesk.Ssh;

public sealed record SudoAnswer(byte[] Password,bool Remember,bool Save = false);

// One instance per live SSH transport. A grant is never a persistent root shell.
public sealed class Privileges(Func<byte[],byte[]>? protect = null,Func<byte[],byte[]>? unprotect = null) : IDisposable
{
    private readonly object gate = new();
    private readonly SemaphoreSlim serial = new(1);
    private CancellationTokenSource epoch = new();
    private byte[]? cached;
    private long until;
    private bool disposed;
    public bool Active { get { lock (gate) return until > Environment.TickCount64; } }
    public event Action<int>? Changed;
    public const int Lifetime = 900;

    public static bool Requires(string action,bool active) => action switch
    {
        "sudoProbe" or "sudoList" or "sudoRead" or "sudoWrite" or "sudoMode" or "linuxPolicy" or
        "linuxRootCheck" or "linuxMembership" or "linuxRules" or "nftables" or "linuxService" or
        "linuxStopProcess" or "nginxCheck" or "nginxReload" => true,
        "journal" or "linuxNet" or "linuxProcesses" => active,
        _ => false
    };

    public void Revoke()
    {
        CancellationTokenSource previous;
        lock (gate)
        {
            previous = epoch;
            epoch = new();
            Clear();
            Changed?.Invoke(0);
        }
        previous.Cancel();
        previous.Dispose();
    }

    private void Clear()
    {
        if (cached != null) CryptographicOperations.ZeroMemory(cached);
        cached = null;
        until = 0;
    }

    public void Dispose()
    {
        lock (gate) { disposed = true; Changed = null; }
        Revoke();
    }

    private async Task Expire(CancellationToken token)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(Lifetime),token); }
        catch (OperationCanceledException) { return; }
        lock (gate)
        {
            if (token.IsCancellationRequested) return;
            Clear();
            Changed?.Invoke(0);
        }
    }

    public async Task<ServerResult> Execute(Session session, Profile profile, ServerRequest request,
        Func<CancellationToken,Task<SudoAnswer>> ask,Action<byte[]> save,CancellationToken cancellation)
    {
        CancellationToken generation;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            generation = epoch.Token;
        }
        using var lease = CancellationTokenSource.CreateLinkedTokenSource(generation,cancellation);
        var token = lease.Token;
        await serial.WaitAsync(token);
        SudoAnswer? answer = null;
        try
        {
            var action = request.Action;
            if (!Requires(action,Active) || profile.Legacy || profile.LocalShell || profile.Sudo == "off")
                throw new ServerError("sudoDisabled");
            var plan = action switch
            {
                "sudoProbe" => new ServerPlan("/usr/bin/id -u"),
                "linuxPolicy" => LinuxTools.Policy(profile,request),
                _ => ServerPlan.Build(request)
            };
            var uid = await session.Execute(new("id -u"),token);
            if (!uint.TryParse(uid.Text.Trim(),out var user)) throw new ServerError("linuxPrivilege");
            var root = user == 0;
            if (action == "linuxStopProcess" && !root)
            {
                // An ordinary user can signal their own process without sudo.
                var owner = await session.Execute(new("ps -p "+request.Name+" -o uid="),token);
                if (uint.TryParse(owner.Text.Trim(),out var processUser) && processUser == user)
                    return await session.Execute(plan,token);
            }
            if (root && action == "sudoProbe") return new("root",false);
            async Task<byte[]> Password(CancellationToken promptToken)
            {
                if (answer != null) return answer.Password;
                lock (gate)
                {
                    token.ThrowIfCancellationRequested();
                    if (Active && cached != null) answer = new(unprotect?.Invoke(cached) ?? cached.ToArray(),false);
                }
                answer ??= await ask(promptToken);
                if (answer.Password.Length is 0 or > 1024 || answer.Password.Any(b => b is 0 or 10 or 13))
                    throw new InvalidDataException();
                return answer.Password;
            }

            var result = await session.Elevated(action,plan,root,profile.Sudo=="nopass",Password,token);
            if (action == "sudoProbe" && result.Text.Trim() != "0") throw new ServerError("linuxPrivilege");
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                if (answer?.Save == true) save(answer.Password);
                if (!root && !Active && (answer?.Remember == true || answer == null && action == "sudoProbe"))
                {
                    Clear();
                    cached = answer == null ? null : protect?.Invoke(answer.Password) ?? answer.Password.ToArray();
                    until = Environment.TickCount64 + Lifetime * 1000;
                    Changed?.Invoke(Lifetime);
                    _ = Expire(generation);
                }
            }
            return result;
        }
        catch (ServerError e) when (e.Message is "sudoRejected" or "linuxPrivilege")
        {
            Revoke();
            throw;
        }
        finally
        {
            if (answer != null) CryptographicOperations.ZeroMemory(answer.Password);
            serial.Release();
        }
    }
}

public sealed partial class Session
{
    internal async Task<ServerResult> Elevated(string action,ServerPlan plan,bool root,bool noPassword,
        Func<CancellationToken,Task<byte[]>> password,CancellationToken token)
    {
        const string oldPrefix = "sudo -n -- ";
        var command = plan.Command.StartsWith(oldPrefix,StringComparison.Ordinal) ? plan.Command[oldPrefix.Length..] : plan.Command;
        if (action == "linuxProcesses") command = command["LC_ALL=C ".Length..];
        if (action == "nginxReload")
        {
            await Elevated("nginxCheck",new("/usr/sbin/nginx -t"),root,noPassword,password,token);
            command = "systemctl --no-ask-password reload nginx.service";
        }
        if (action == "nginxCheck") command = "/usr/sbin/nginx -t 2>&1";
        var guard = "";
        if (action == "linuxStopProcess")
        {
            var cut = command.IndexOf("kill -TERM",StringComparison.Ordinal);
            guard = command[..cut];
            command = "/bin/"+command[cut..];
        }
        if (root || noPassword)
            return await Execute(plan with {Command=guard+(root ? "" : "/usr/bin/sudo -k -n -- ")+command},token);

        // sudo must own stdin exclusively during authentication. Static audit scripts can
        // travel as a shell argument. File contents are sent only after helper startup.
        string? payload = plan.Input;
        if (action is "linuxPolicy" or "linuxRootCheck")
        {
            var script = payload!.Replace("'","'\"'\"'");
            command = command.Replace(" -s -- "," -s ",StringComparison.Ordinal).Replace(" -s"," -c '"+script+"' hostdesk",StringComparison.Ordinal);
            payload = null;
        }
        var challenge = "HD_"+Guid.NewGuid().ToString("N");
        const string ready = "HOSTDESK_INPUT_READY";
        if (payload != null)
        {
            if (action is not ("sudoList" or "sudoRead" or "sudoWrite" or "sudoMode")) throw new InvalidDataException();
            command = command.Replace(" -I -c '"," -I -c 'import sys; print(\""+ready+"\",file=sys.stderr,flush=True)\n",StringComparison.Ordinal);
        }
        // Redirections intended for the target must never merge sudo prompts into stdout.
        if (action == "nginxCheck") command = "/usr/sbin/nginx -t";
        using var channel = ssh.CreateCommand(guard+"/usr/bin/sudo -k -S -p "+challenge+" -- "+command);
        channel.CommandTimeout = TimeSpan.FromSeconds(120);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(channel.CommandTimeout);
        var ct = timeout.Token;
        var execution = channel.ExecuteAsync(ct);
        using var input = channel.CreateInputStream();
        var stdout = ServerTools.Drain(channel.OutputStream,plan.Log ? 512*1024 : 4*1024*1024,ct);
        var sent = false;
        var started = false;
        var errors = new StringBuilder();
        var buffer = new byte[4096];
        try
        {
            int length;
            while ((length = await channel.ExtendedOutputStream.ReadAsync(buffer,ct)) > 0)
            {
                errors.Append(Encoding.UTF8.GetString(buffer,0,length));
                if (errors.Length > 65536) errors.Remove(0,errors.Length-65536);
                var text = errors.ToString();
                if (!started && text.Contains(challenge,StringComparison.Ordinal))
                {
                    if (sent) throw new ServerError("sudoRejected");
                    sent = true;
                    errors.Clear();
                    var secret = await password(ct);
                    ct.ThrowIfCancellationRequested();
                    await input.WriteAsync(secret,ct);
                    await input.WriteAsync(new byte[]{10},ct);
                    await input.FlushAsync(ct);
                }
                if (payload != null && !started && text.Contains(ready,StringComparison.Ordinal))
                {
                    started = true;
                    errors.Clear();
                    await input.WriteAsync(Encoding.UTF8.GetBytes(payload),ct);
                    input.Close();
                }
            }
            await execution;
            var output = await stdout;
            if (channel.ExitStatus != 0 && sent && errors.ToString().Contains("incorrect password",StringComparison.OrdinalIgnoreCase))
                throw new ServerError("sudoRejected");
            if (action == "nginxCheck" && channel.ExitStatus == 0) output = new(output.Text+errors,false);
            return ServerTools.Result(plan,channel.ExitStatus,output,errors.ToString());
        }
        finally
        {
            timeout.Cancel();
            try { await Task.WhenAll(stdout,execution); } catch { /* original error takes precedence */ }
        }
    }
}
