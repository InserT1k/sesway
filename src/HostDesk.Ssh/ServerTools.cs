using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Renci.SshNet;

namespace HostDesk.Ssh;

public sealed record ServerRequest(string Action,string Context = "",string Namespace = "",string Name = "",
    string Kind = "",string Container = "",int Lines = 300,string Value = "",string Revision = "",string Kubeconfig = "");

public sealed record ServerPlan(string Command,string? Input = null,bool Changes = false,bool Log = false,string Projection = "")
{
    // Machine data only. No interactive shell output gets mixed into these channels.
    public static readonly string Snapshot = """
        export LC_ALL=C PATH=/usr/sbin:/usr/bin:/sbin:/bin
        command -v awk >/dev/null || exit 125
        test -r /proc/stat || test -r /proc/meminfo || exit 125
        awk '/^cpu / {printf "cpu %.0f %.0f\n", $2+$3+$4+$5+$6+$7+$8+$9,$5+$6; exit}' /proc/stat
        awk '/^MemTotal:/ {total=$2} /^MemAvailable:/ {avail=$2} END {if(total && avail!="") print "mem", total,avail}' /proc/meminfo
        df -lkP -x tmpfs -x devtmpfs -x squashfs -x overlay 2>/dev/null | awk 'NR>1 {printf "disk %s %s %s",$2,$3,$5; for(i=6;i<=NF;i++) printf " %s",$i; print ""}'
        if ! df -lkP -x tmpfs -x devtmpfs -x squashfs -x overlay / >/dev/null 2>&1; then
          df -kP / | awk 'NR==2 {print "disk",$2,$3,$5,"/"}'
        fi
        who 2>/dev/null | awk '{print "user",$0}'
        if command -v loginctl >/dev/null; then loginctl list-sessions --no-legend --no-pager 2>/dev/null | awk '{print "session",$0}'; fi
        uptime -p 2>/dev/null || :
        awk '{print "load",$1,$2,$3}' /proc/loadavg
        awk '/^SwapTotal:/ {t=$2} /^SwapFree:/ {print "swap",t-$2,t}' /proc/meminfo
        awk -F'[: ]+' 'NR>2 && $0 !~ /lo:/ {sub(/^ +/,""); down+=$2; up+=$10} END {printf "network %.0f %.0f\n",down,up}' /proc/net/dev
        awk '$3~/^(sd[a-z]+|vd[a-z]+|xvd[a-z]+|nvme[0-9]+n[0-9]+|mmcblk[0-9]+)$/ {r+=$6; w+=$10} END {printf "io %.0f %.0f\n",r*512,w*512}' /proc/diskstats
        for f in /sys/class/thermal/thermal_zone*/temp /sys/class/hwmon/hwmon*/temp*_input; do
          if test -r "$f"; then awk '$1>0 && $1<150000 {print "temp",$1/1000}' "$f" 2>/dev/null; fi
        done
        sleep 0.3
        awk '/^cpu / {printf "cpu %.0f %.0f\n", $2+$3+$4+$5+$6+$7+$8+$9,$5+$6; exit}' /proc/stat
        exit 0
        """.ReplaceLineEndings("\n");

    public static ServerPlan Build(ServerRequest r)
    {
        if (!string.IsNullOrEmpty(r.Kubeconfig))
        {
            if (!Regex.IsMatch(r.Kubeconfig,@"\A/[a-zA-Z0-9_./-]{1,1023}\z")) throw new InvalidDataException();
            var inner = Build(r with { Kubeconfig = "" });
            if (!inner.Command.StartsWith("kubectl ",StringComparison.Ordinal) && !inner.Command.StartsWith("helm ",StringComparison.Ordinal))
                throw new InvalidDataException();
            return inner with {Command = $"export KUBECONFIG='{r.Kubeconfig}' && "+inner.Command};
        }
        static string Name(string s)
        {
            if (s == null || s.Length > 253 || !Regex.IsMatch(s,@"\A[a-z0-9][a-z0-9.-]*\z")) throw new InvalidDataException();
            return s;
        }
        static string Context(string s)
        {
            if (string.IsNullOrWhiteSpace(s) || s.Length > 512 || s.Any(char.IsControl) || s.Contains('\''))
                throw new InvalidDataException();
            return "'" + s + "'";
        }
        if (r.Lines is < 1 or > 5000) throw new InvalidDataException();
        var n = r.Lines.ToString(System.Globalization.CultureInfo.InvariantCulture);
        switch (r.Action)
        {
            case "zip" or "unzip" or "sudoRead" or "sudoWrite" or "sudoList" or "sudoMode":
                if (!r.Name.StartsWith('/') || r.Name.Any(char.IsControl) || r.Value.Length > 524288)
                    throw new InvalidDataException();
                return new(LinuxTools.Python("files",r.Action.StartsWith("sudo",StringComparison.Ordinal)),
                    JsonSerializer.Serialize(new { op=r.Action,path=r.Name,text=r.Value,revision=r.Revision }),
                    r.Action is not ("sudoRead" or "sudoList"));
            case "script" when r.Value.Length is > 0 and <= 65536 && !r.Value.Contains('\0'):
                return new("/bin/sh -s --",r.Value.ReplaceLineEndings("\n")+"\n",true,Log:true);
            case "metrics": return new(Snapshot);
            case "journal":
                if (r.Name.Length > 0 && !Regex.IsMatch(r.Name,@"\A[a-zA-Z0-9][a-zA-Z0-9_.@:-]{0,190}\z"))
                    throw new InvalidDataException();
                return new($"journalctl --no-pager -o short-iso -n {n}" + (r.Name == "" ? "" : $" --unit={r.Name}"),Log:true);
            case "dockerContexts": return new("docker context ls --format '{{json .}}'");
            case "contexts": return new("kubectl config get-contexts -o name && printf '\\n' && (kubectl config current-context 2>/dev/null || :)");
        }
        if (r.Action == "nftables" || r.Action.StartsWith("linux",StringComparison.Ordinal) || r.Action.StartsWith("nginx",StringComparison.Ordinal))
            return LinuxTools.Build(r);
        if (r.Action.StartsWith("docker",StringComparison.Ordinal))
        {
            var docker = "docker --context " + Context(r.Context);
            if (r.Action == "dockerProject")
            {
                if (!r.Name.StartsWith('/') || r.Name.Length>1024 || r.Name.Any(char.IsControl) || r.Name.Contains('\''))
                    throw new InvalidDataException();
                var verb = r.Value switch
                {
                    "up" => "up -d", "restart" or "stop" or "start" or "down" or "pull" or "build" or "ps" => r.Value,
                    "validate" => "config --quiet","logs" => "logs --tail 200 --no-color",
                    _ => throw new InvalidDataException()
                };
                var compose = docker+" compose -f compose.yaml";
                return new($"cd '{r.Name}' && {compose} config --quiet && {compose} {verb} 2>&1",
                    Changes:r.Value is not ("ps" or "logs" or "validate"),Log:true);
            }
            if (r.Action == "dockerManage")
            {
                if (r.Kind is not ("image" or "network" or "volume" or "container")) throw new InvalidDataException();
                if (r.Value == "prune") return new($"{docker} {r.Kind} prune --force",Changes:true);
                if (!Regex.IsMatch(r.Name,@"\A[a-zA-Z0-9][a-zA-Z0-9.@_:/-]{0,254}\z")) throw new InvalidDataException();
                var verb = (r.Kind,r.Value) switch
                {
                    ("image","pull") => "pull", ("network" or "volume","create") => "create",
                    ("image" or "network" or "volume","rm") => "rm",
                    _ => throw new InvalidDataException()
                };
                return new($"{docker} {r.Kind} {verb} {r.Name}",Changes:true);
            }
            if (r.Action == "dockerInventory") return new(docker + (r.Kind switch
            {
                "images" => " image ls",
                "volumes" => " volume ls",
                "networks" => " network ls",
                "disk" => " system df",
                "compose" => " compose ls --all",
                _ => throw new InvalidDataException()
            }));
            if (r.Action == "dockerList") return new(docker + " ps -a --no-trunc --format '{{.ID}}\\t{{.Names}}\\t{{.Image}}\\t{{.State}}\\t{{.Status}}\\t{{.Ports}}'");
            if (r.Action == "dockerStats") return new(docker + " stats --no-stream --format '{{json .}}'");
            if (!Regex.IsMatch(r.Name,@"\A[a-f0-9]{64}\z")) throw new InvalidDataException();
            return r.Action switch
            {
                "dockerLogs" => new($"{docker} logs --timestamps --tail {n} {r.Name} 2>&1",Log:true),
                "dockerStart" => new($"{docker} start {r.Name}",Changes:true),
                "dockerStop" => new($"{docker} stop {r.Name}",Changes:true),
                "dockerRestart" => new($"{docker} restart {r.Name}",Changes:true),
                "dockerPause" => new($"{docker} pause {r.Name}",Changes:true),
                "dockerResume" => new($"{docker} unpause {r.Name}",Changes:true),
                "dockerPolicy" when r.Value is "always" or "unless-stopped" or "no" or "on-failure" =>
                    new($"{docker} update --restart={r.Value} {r.Name}",Changes:true),
                _ => throw new InvalidDataException()
            };
        }
        var kube = $"kubectl --request-timeout=20s --context={Context(r.Context)}";
        if (r.Action == "namespaces") return new(kube + " get namespaces -o jsonpath='{range .items[*]}{.metadata.name}{\"\\n\"}{end}'");
        kube += $" --namespace={Name(r.Namespace)}";
        var workloads = r.Kind is "deployments" or "statefulsets" or "daemonsets";
        switch (r.Action)
        {
            case "resources" when r.Kind is "ingresses" or "nodes" or "pvc" or "cronjobs" or "jobs" or "replicasets":
                return new($"{kube} get {r.Kind}");
            case "resources" when r.Kind == "helm":
                return new($"helm list --kube-context={Context(r.Context)} --namespace={Name(r.Namespace)} --max 500");
            case "rollback" when workloads && Regex.IsMatch(r.Value,@"\A[1-9][0-9]{0,8}\z"):
                return new($"{kube} rollout undo {r.Kind}/{Name(r.Name)} --to-revision={r.Value}",Changes:true);
            case "groupLogs" when Regex.IsMatch(r.Value,@"\A[a-zA-Z0-9_./-]+=[a-zA-Z0-9_.-]+\z"):
                return new($"{kube} logs -l {r.Value} --all-containers --prefix --timestamps --tail={n} --max-log-requests=8",Log:true);
            case "manifest" when workloads || r.Kind is "services" or "ingresses" or "cronjobs":
                return new($"{kube} get {r.Kind}/{Name(r.Name)} -o yaml");
            case "replaceYaml" when workloads || r.Kind is "services" or "ingresses" or "cronjobs":
                if (r.Value.Length is 0 or > 524288) throw new InvalidDataException();
                return new($"{kube} replace -f - -o name",r.Value,true);
            case "history" when workloads:
                return new($"{kube} rollout history {r.Kind}/{Name(r.Name)}");
            case "resources" when workloads || r.Kind is "pods" or "services" or "events" or "configmaps":
                // Avoid returning ConfigMap values, Pod environment variables or annotations in list calls.
                if (r.Kind == "configmaps") return new(kube + " get configmaps -o name");
                return new($"{kube} get {r.Kind} -o json",Projection:r.Kind);
            case "config": return new($"{kube} get configmap {Name(r.Name)} -o json",Projection:"config");
            case "patch":
                if (!Regex.IsMatch(r.Revision,@"\A[0-9]{1,64}\z") || r.Value.Length > 524288) throw new InvalidDataException();
                var fields = JsonSerializer.Deserialize<Dictionary<string,string>>(r.Value);
                if (fields == null || fields.Any(k => k.Value == null || !Regex.IsMatch(k.Key,@"\A[-._a-zA-Z0-9]{1,253}\z")))
                    throw new InvalidDataException();
                var patch = JsonSerializer.Serialize(new object[] {
                    new { op = "test", path = "/metadata/resourceVersion", value = r.Revision },
                    new { op = "add", path = "/data", value = fields }
                });
                return new($"{kube} patch configmap {Name(r.Name)} --type=json --patch-file=/dev/stdin -o name",patch,true);
            case "rollout" when workloads:
                return new($"{kube} rollout restart {r.Kind}/{Name(r.Name)}",Changes:true);
            case "scale" when r.Kind is "deployments" or "statefulsets":
                if (!Regex.IsMatch(r.Value,@"\A[0-9]{1,4}\z") || !Regex.IsMatch(r.Revision,@"\A[0-9]{1,64}\z"))
                    throw new InvalidDataException();
                return new($"{kube} scale {r.Kind}/{Name(r.Name)} --resource-version={r.Revision} --replicas={r.Value}",Changes:true);
            case "podLogs" or "oldLogs":
                return new($"{kube} logs {Name(r.Name)} --container={Name(r.Container)} --timestamps --tail={n}" +
                    (r.Action == "oldLogs" ? " --previous" : ""),Log:true);
            default: throw new InvalidDataException();
        }
    }
}

public sealed class ServerError(string code) : Exception(code);
public sealed record ServerResult(string Text,bool Truncated);

internal static class ServerTools
{
    // The WebView only needs display fields. Keep env, annotations, volume sources,
    // managed fields and unrelated ConfigMap binaryData out of the UI bridge.
    private static string Project(string text,string kind)
    {
        var root = JsonNode.Parse(text) ?? throw new InvalidDataException();
        if (kind == "config")
            return JsonSerializer.Serialize(new { data = root["data"], immutable = root["immutable"],
                metadata = new { resourceVersion = root["metadata"]?["resourceVersion"] } });
        string[] fields = kind switch
        {
            "pods" => ["spec.containers.name","spec.initContainers.name","spec.nodeName","status.phase","status.podIP",
                "status.conditions.type","status.conditions.status","status.containerStatuses.state.waiting.reason",
                "status.containerStatuses.restartCount"],
            "services" => ["spec.type","spec.clusterIP","spec.ports.port","spec.ports.protocol"],
            "events" => ["lastTimestamp","eventTime","series.lastObservedTime","series.count","involvedObject.name",
                "regarding.name","reason","message","note","count","type"],
            _ => ["spec.replicas","spec.template.spec.containers.image","status.desiredNumberScheduled",
                "status.readyReplicas","status.numberReady"]
        };
        static void Filter(JsonNode? node,string[] paths)
        {
            if (node is JsonArray list)
            {
                foreach (var item in list) Filter(item,paths);
            }
            if (node is not JsonObject obj) return;
            foreach (var key in obj.Select(k => k.Key).ToArray())
            {
                var prefix = key + ".";
                var children = paths.Where(x => x.StartsWith(prefix,StringComparison.Ordinal))
                    .Select(x => x[prefix.Length..]).ToArray();
                if (children.Length > 0) Filter(obj[key],children);
                else if (!paths.Contains(key) || obj[key] is JsonObject or JsonArray) obj.Remove(key);
            }
        }
        var items = root["items"]?.AsArray() ?? throw new InvalidDataException();
        Filter(items,["metadata.name","metadata.creationTimestamp","metadata.resourceVersion",..fields]);
        return JsonSerializer.Serialize(new { items });
    }

    // Always drain both channels. Keep a bounded suffix for logs, reject partial structured responses.
    internal static async Task<ServerResult> Drain(Stream stream,int limit,CancellationToken token)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[32768];
        bool truncated = false;
        int n;
        while ((n = await stream.ReadAsync(chunk,token)) > 0)
        {
            if (buffer.Length+n > limit)
            {
                var keep = (int)buffer.Length+n-limit;
                buffer.GetBuffer().AsSpan(keep,(int)buffer.Length-keep).CopyTo(buffer.GetBuffer());
                buffer.SetLength(buffer.Length-keep);
                truncated = true;
            }
            buffer.Write(chunk,0,n);
        }
        return new(Encoding.UTF8.GetString(buffer.GetBuffer(),0,(int)buffer.Length),truncated);
    }

    public static async Task<ServerResult> Run(SshClient ssh,ServerPlan plan,CancellationToken token)
    {
        using var command = ssh.CreateCommand(plan.Command);
        command.CommandTimeout = TimeSpan.FromSeconds(plan.Changes ? 60 : 25);
        var execution = command.ExecuteAsync(token);
        var stdout = Drain(command.OutputStream,plan.Log ? 512*1024 : 4*1024*1024,token);
        var stderr = Drain(command.ExtendedOutputStream,65536,token);
        if (plan.Input != null)
        {
            using var input = command.CreateInputStream();
            await input.WriteAsync(Encoding.UTF8.GetBytes(plan.Input),token);
        }
        await Task.WhenAll(execution,stdout,stderr);
        return Result(plan,command.ExitStatus,await stdout,(await stderr).Text);
    }

    internal static ServerResult Result(ServerPlan plan,int? status,ServerResult output,string error)
    {
        if (status != 0)
        {
            bool Has(string needle) => error.Contains(needle,StringComparison.OrdinalIgnoreCase);
            throw new ServerError(status switch
            {
                _ when Has("hostdesk:unsafeFile") && plan.Input?.StartsWith("{\"op\":\"sudo",StringComparison.Ordinal) == true => "sudoUnsafe",
                _ when Has("hostdesk:newSession") => "linuxNewSession",
                _ when Has("hostdesk:noTrial") => "linuxNoTrial",
                _ when Has("hostdesk:pending") => "linuxPending",
                _ when Has("hostdesk:account") => "linuxAccountError",
                _ when Has("hostdesk:firewall") => "linuxFirewallError",
                _ when Has("hostdesk:dropin") => "linuxDropin",
                _ when Has("sudo:") || Has("password is required") => "linuxPrivilege",
                127 => "cliMissing",
                _ when Has("freezer not supported") => "noFreezer",
                _ when plan.Command == ServerPlan.Snapshot => "metricsUnavailable",
                _ when Has("forbidden") || Has("permission denied") || Has("unauthorized") => "denied",
                _ when Has("conflict") || Has("test failed") || Has("test operation") => "remoteChanged",
                _ when Has("notfound") || Has("no such container") => "resourceGone",
                _ when plan.Input == LinuxTools.Harden => "linuxGuardError",
                _ when plan.Input == LinuxTools.Check => "metricsUnavailable",
                _ when plan.Command == "/bin/sh -s --" => "serviceFailed",
                _ when plan.Input != null && plan.Command.Contains("patch configmap",StringComparison.Ordinal) => "patchFailed",
                _ => "serviceFailed"
            });
        }
        if (output.Truncated && !plan.Log) throw new ServerError("manyResources");
        return plan.Projection == "" ? output : new(Project(output.Text,plan.Projection),false);
    }
}
