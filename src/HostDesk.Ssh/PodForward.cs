using System.Globalization;
using System.Text.RegularExpressions;

namespace HostDesk.Ssh;

public sealed partial class Session
{
    private readonly Dictionary<Route,CancellationTokenSource> podRoutes = new();
    private readonly HashSet<CancellationTokenSource> starting = new();

    public static string PodCommand(ServerRequest request)
    {
        // Reuse kubectl's validation of context, namespace, pod name and kubeconfig.
        _ = ServerPlan.Build(request with {Action="podLogs",Container="main",Kind="pods"});
        if (!Regex.IsMatch(request.Value,@"\A[1-9][0-9]{0,4}\z") || !ushort.TryParse(request.Value,out _))
            throw new InvalidDataException();
        return LinuxTools.Python("forward")+
            $" '{request.Context}' '{request.Namespace}' '{request.Kubeconfig}' '{request.Name}' {request.Value}";
    }

    public Task<Route> ForwardPod(ServerRequest request,CancellationToken token)
    {
        var command = PodCommand(request);
        var stop = new CancellationTokenSource();
        var ready = new TaskCompletionSource<Route>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (forwards)
        {
            ObjectDisposedException.ThrowIf(disposed != 0,this);
            if (starting.Count + podRoutes.Count >= 8) throw new ServerError("busy");
            starting.Add(stop);
        }
        _ = Run();
        return ready.Task;

        async Task Run()
        {
            Route? route = null;
            CancellationTokenRegistration cleanup = default;
            try
            {
                using var cancel = token.Register(stop.Cancel);
                using var channel = ssh.CreateCommand(command);
                var execution = channel.ExecuteAsync();
                using var input = channel.CreateInputStream();
                using var reader = new StreamReader(channel.OutputStream);
                try
                {
                    var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20),stop.Token);
                    if (!ushort.TryParse(line,NumberStyles.None,CultureInfo.InvariantCulture,out var port) || port < 1024)
                        throw new IOException();
                    lock (forwards)
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        var relay = OpenGateway("127.0.0.1",port);
                        cleanup = stop.Token.Register(relay.Close);
                        route = new Route("pod",(uint)relay.Port,request.Name,uint.Parse(request.Value,CultureInfo.InvariantCulture));
                        starting.Remove(stop);
                        podRoutes.Add(route,stop);
                        ready.SetResult(route);
                    }
                    while (!execution.IsCompleted && !stop.IsCancellationRequested)
                    {
                        if (await Task.WhenAny(execution,Task.Delay(8000,stop.Token)) == execution) break;
                        await input.WriteAsync(new byte[] {10},stop.Token);
                    }
                }
                finally
                {
                    input.Close();
                    await execution.WaitAsync(TimeSpan.FromSeconds(5));
                }
            }
            catch (Exception e) { ready.TrySetException(e); }
            finally
            {
                lock (forwards)
                {
                    starting.Remove(stop);
                    if (route != null && podRoutes.GetValueOrDefault(route) == stop) podRoutes.Remove(route);
                    stop.Cancel();
                    cleanup.Dispose();
                }
                stop.Dispose();
            }
        }
    }
}
