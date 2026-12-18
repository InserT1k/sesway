using HostDesk.Core;
using System.Text.RegularExpressions;

namespace HostDesk.Ssh;

public static class LinuxTools
{
    private static string Resource(string name,string extension = ".sh")
    {
        using var source = typeof(LinuxTools).Assembly.GetManifestResourceStream("HostDesk.Ssh.Linux."+name+extension)
            ?? throw new InvalidDataException();
        using var reader = new StreamReader(source);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }
    internal static string Python(string module,bool sudo = false)
    {
        var code = Resource(module,".py").Replace("'","'\"'\"'");
        return (sudo ? "sudo -n -- " : "")+"/usr/bin/python3 -I -c '"+code+"'";
    }
    public static readonly string Check = Resource("check");
    public static readonly string Harden = Resource("harden");
    public static ServerPlan Policy(Profile p,ServerRequest r)
    {
        if (p.LocalShell || p.Rdp != null || r.Kind is not ("create" or "ssh" or "ufw" or "accept" or "revert"))
            throw new InvalidDataException();
        if (r.Kind != "create" && (p.User == "root" || p.Auth is not ("managed" or "agent" or "key") || p.Legacy))
            throw new ServerError("linuxKeyRequired");
        var user = r.Kind == "create" ? r.Name : p.User;
        if (user == null || user == "root" || !Regex.IsMatch(user,@"\A[a-z_][a-z0-9_-]{0,30}\z")) throw new InvalidDataException();
        string key = "";
        if (r.Kind == "create")
        {
            if (!Regex.IsMatch(r.Value,@"\Assh-ed25519 [a-zA-Z0-9+/]{68}\z")) throw new ServerError("linuxPublic");
            key = r.Value;
        }
        var web = r.Kind == "ufw" && r.Value == "web" ? "web" : "closed";
        var prefix = p.User == "root" ? "" : "sudo -n -- ";
        // Only the audited embedded script travels over stdin. No remotely supplied shell code.
        return new($"{prefix}/bin/bash -s -- {r.Kind} {user} \"$SSH_CONNECTION\" '{key}' {web}",Harden,true);
    }

    public static ServerPlan Build(ServerRequest r)
    {
        static string Unit(string name)
        {
            if (!Regex.IsMatch(name,@"\A[a-zA-Z0-9_][a-zA-Z0-9_.@:-]{0,180}\.service\z")) throw new InvalidDataException();
            return name;
        }
        switch (r.Action)
        {
            case "linuxCheck": return new("/bin/sh -s",Check);
            case "linuxRootCheck": return new("sudo -n -- /bin/sh -s",Check);
            case "linuxProcesses": return new("LC_ALL=C ps -eo pid=,user=,pcpu=,pmem=,etime=,comm= --sort=-pcpu");
            case "linuxStopProcess":
                if (!int.TryParse(r.Name,out int pid) || pid < 2 || r.Name != pid.ToString() ||
                    !Regex.IsMatch(r.Value,@"\A[a-zA-Z0-9_][a-zA-Z0-9._-]{0,63}\z")) throw new InvalidDataException();
                return new($"test \"$(ps -p {pid} -o comm=)\" = '{r.Value}' && kill -TERM {pid}",Changes:true);
            case "linuxServices": return new("systemctl list-units --type=service --all --plain --no-legend --no-pager");
            case "linuxService" when r.Value is "restart" or "start" or "stop" or "enable" or "disable":
                return new($"systemctl --no-ask-password {r.Value} -- {Unit(r.Name)}",Changes:true);
            case "linuxAccounts": return new("awk -F: '{print $1,$3,$4,$6,$7}' /etc/passwd && awk -F: '{print $1,$3,$4}' /etc/group");
            case "linuxTimers": return new("systemctl list-timers --all --no-pager; crontab -l 2>/dev/null || echo '—'");
            case "linuxNet": return new("ss -antup");
            case "nftables": return new("nft list ruleset");
            case "linuxMembership" when r.Kind is "add" or "remove":
                if (new[] {r.Name,r.Value}.Any(s => !Regex.IsMatch(s,@"\A[a-z_][a-z0-9_-]{0,30}\z") || s == "root"))
                    throw new InvalidDataException();
                return new("sudo -n -- gpasswd "+(r.Kind == "add" ? "-a " : "-d ")+r.Name+" "+r.Value,Changes:true);
            case "linuxCron": return new("LC_ALL=C crontab -l 2>&1 || :");
            case "linuxSaveCron":
                if (r.Value.Length > 262144 || r.Value.Contains('\0') || !Regex.IsMatch(r.Revision,@"\A[a-f0-9]{64}\z"))
                    throw new InvalidDataException();
                return new("current=$(LC_ALL=C crontab -l 2>&1 || :) && test \"$(printf %s \"$current\" | sha256sum | cut -d' ' -f1)\" = "
                    +r.Revision+" && crontab -",r.Value.TrimEnd('\n')+"\n",true);
            case "linuxQuery":
                if (string.IsNullOrWhiteSpace(r.Value) || r.Value.Length > 65536 || r.Value.Contains('\0')) throw new InvalidDataException();
                var cli = r.Kind switch
                {
                    "postgres" => "psql -X -w -v ON_ERROR_STOP=1 -P pager=off",
                    "mysql" => "mysql --batch --binary-mode",
                    "redis" => "redis-cli -e --no-raw",
                    _ => throw new InvalidDataException()
                };
                return new(cli+" 2>&1",r.Value+"\n",true,Log:true);
            case "linuxRules": return new("ufw status verbose");
            case "nginxCheck": return new("nginx -t 2>&1 || :");
            case "nginxReload": return new("nginx -t && systemctl --no-ask-password reload nginx.service",Changes:true);
            case "linuxStats": return new("uptime; cat /proc/loadavg; free -h; cat /proc/net/dev; cat /proc/diskstats; for t in /sys/class/thermal/thermal_zone*/temp; do if test -r \"$t\"; then cat \"$t\"; fi; done");
            default: throw new InvalidDataException();
        }
    }
}
