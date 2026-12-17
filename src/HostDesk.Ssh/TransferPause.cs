namespace HostDesk.Ssh;

public sealed class TransferPause
{
    private TaskCompletionSource? resume;
    public void Pause() => Interlocked.CompareExchange(ref resume,
        new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), null);
    public void Resume() => Interlocked.Exchange(ref resume,null)?.TrySetResult();
    public Task Wait(CancellationToken token) =>
        Volatile.Read(ref resume)?.Task.WaitAsync(token) ?? Task.CompletedTask;
}
