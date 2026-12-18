using System.Collections.Concurrent;

namespace Sesway.Linux;

// Runs await continuations on the GTK main loop, like the WPF dispatcher does on Windows.
// The controller relies on this: it touches the window and dialogs after awaiting work.
internal sealed class MainLoopContext : SynchronizationContext
{
    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> queue = new();
    private int scheduled;
    private readonly int thread = Environment.CurrentManagedThreadId;

    public override void Post(SendOrPostCallback callback, object? state)
    {
        queue.Enqueue((callback,state));
        if (Interlocked.Exchange(ref scheduled,1) == 0)
            GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_DEFAULT,Drain);
    }

    public override void Send(SendOrPostCallback callback, object? state)
    {
        if (Environment.CurrentManagedThreadId == thread)
        {
            callback(state);
            return;
        }
        using var done = new ManualResetEventSlim();
        Exception? failure = null;
        Post(_ =>
        {
            try { callback(state); }
            catch (Exception error) { failure = error; }
            finally { done.Set(); }
        },null);
        done.Wait();
        if (failure != null) throw new AggregateException(failure);
    }

    public override SynchronizationContext CreateCopy() => this;

    private bool Drain()
    {
        Volatile.Write(ref scheduled,0);
        var previous = Current;
        SetSynchronizationContext(this);
        try
        {
            while (queue.TryDequeue(out var item)) item.Callback(item.State);
        }
        finally { SetSynchronizationContext(previous); }
        return false;
    }
}
