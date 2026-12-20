using System.Net.Sockets;
using System.Threading.Channels;

namespace Sesway.Core;

// The raw TCP stream of a VNC server. The interface speaks RFB itself and draws the screen;
// this side only carries bytes, in order, in both directions.
public sealed class VncLink : IDisposable
{
    private readonly TcpClient client;
    private readonly NetworkStream stream;
    private readonly Channel<byte[]> outgoing = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(4096)
        { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private int disposed;

    private VncLink(TcpClient client)
    {
        this.client = client;
        client.NoDelay = true;
        stream = client.GetStream();
    }

    public static async Task<VncLink> Connect(string host, int port, int timeoutSeconds, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 300)));
        // Dual-stack where the system has IPv6, IPv4 otherwise.
        var client = new TcpClient();
        try
        {
            await client.ConnectAsync(host, port, limit.Token);
            return new VncLink(client);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            client.Dispose();
            throw new TimeoutException();
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    // Keeps the order in which the interface sent its messages; a full queue means the server stopped reading.
    public bool Send(byte[] data) => data.Length is > 0 and <= 1024 * 1024 && outgoing.Writer.TryWrite(data);

    // Runs until either side closes. Received bytes go out in chunks of at most 256 KB.
    public async Task Run(Func<byte[], Task> receive, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var writer = Task.Run(async () =>
        {
            try
            {
                await foreach (var data in outgoing.Reader.ReadAllAsync(stop.Token))
                    await stream.WriteAsync(data, stop.Token);
            }
            finally { stop.Cancel(); }
        }, CancellationToken.None);
        var buffer = new byte[256 * 1024];
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(buffer, stop.Token);
                if (read == 0) break;
                await receive(buffer[..read]);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        catch (IOException) when (stop.IsCancellationRequested && !token.IsCancellationRequested) { }
        finally
        {
            stop.Cancel();
            outgoing.Writer.TryComplete();
            try { await writer; }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
        }
        token.ThrowIfCancellationRequested();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        outgoing.Writer.TryComplete();
        client.Dispose();
    }
}
