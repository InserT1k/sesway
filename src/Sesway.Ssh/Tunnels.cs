using Renci.SshNet;

namespace Sesway.Ssh;

public sealed record Route(string Kind,uint Bind,string Host,uint Port)
{
    public void Validate()
    {
        if (Kind is not ("local" or "remote" or "socks") || Bind is < 1024 or > 65535 ||
            Port is < 1 or > 65535 || Host.Length > 253 || Uri.CheckHostName(Host) == UriHostNameType.Unknown ||
            Host.Any(c => !char.IsAsciiLetterOrDigit(c) && !".:-".Contains(c)) ||
            Kind == "remote" && Host != "127.0.0.1") throw new InvalidDataException();
    }
}

public sealed partial class Session
{
    private readonly Dictionary<Route,ForwardedPort> tunnels = new();
    private Action? closeGateway;
    public Route[] ChangeRoute(string verb, Route? route)
    {
        lock (forwards)
        {
            ObjectDisposedException.ThrowIf(disposed != 0,this);
            Route[] Active() => [..tunnels.Keys,..podRoutes.Keys];
            if (verb == "list") return Active();
            if (verb == "stop" && route != null && podRoutes.Remove(route,out var pod))
            {
                pod.Cancel();
                return Active();
            }
            if (route == null) throw new InvalidDataException();
            route.Validate();
            if (verb == "stop" && tunnels.Remove(route,out var old)) RemoveForward(old);
            else if (verb == "start" && !tunnels.ContainsKey(route) && tunnels.Count < 24)
            {
                ForwardedPort forward = route.Kind switch
                {
                    "remote" => new ForwardedPortRemote("127.0.0.1",route.Bind,route.Host,route.Port),
                    "socks" => new ForwardedPortDynamic("127.0.0.1",route.Bind),
                    _ => new ForwardedPortLocal("127.0.0.1",route.Bind,route.Host,route.Port)
                };
                try
                {
                    ssh.AddForwardedPort(forward);
                    forward.Start();
                    tunnels.Add(route,forward);
                }
                catch { RemoveForward(forward); throw; }
            }
            else throw new InvalidDataException();
            return Active();
        }
    }

    private void RemoveForward(ForwardedPort item)
    {
        try { ssh.RemoveForwardedPort(item); } catch (Exception) { /* May be disconnected. */ }
        finally { item.Dispose(); }
    }

    // A loopback port that reaches host:port from this server, for a remote screen opened through SSH.
    public (int Port,Action Close) Relay(string host,int port) => OpenGateway(host,port);

    private (int Port,Action Close) OpenGateway(string host,int port)
    {
        lock (forwards)
        {
            ObjectDisposedException.ThrowIf(disposed != 0,this);
            var relay = new ForwardedPortLocal("127.0.0.1",0,host,(uint)port);
            try
            {
                ssh.AddForwardedPort(relay);
                relay.Start();
                return ((int)relay.BoundPort,() => { lock (forwards) { if (disposed == 0) RemoveForward(relay); } });
            }
            catch { RemoveForward(relay); throw; }
        }
    }
}
