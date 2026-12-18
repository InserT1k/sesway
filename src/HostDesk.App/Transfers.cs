using System.Collections.Concurrent;
using HostDesk.Core;
using HostDesk.Ssh;
using System.IO;

namespace HostDesk.App;

internal sealed class Transfers
{
    private sealed record Job(bool Upload, string Folder, string Local, string Name, LocalTargetState? TargetState)
    {
        public CancellationTokenSource? Cancellation;
        public readonly object Gate = new();
        public TransferCheckpoint Checkpoint { get; } = new();
        public TransferPause Pause { get; } = new();
    }

    private readonly ConcurrentDictionary<Guid, Job> jobs = new();
    private readonly SemaphoreSlim slots = new(3);

    public object Pick(IDesktop desktop, RemoteFiles files, string? remote,string[]? dropped = null)
    {
        if (remote != null && !SafeName.Valid(remote)) throw new InvalidDataException();
        var folder = files.Directory;
        var paths = dropped ?? (remote == null ? desktop.OpenFiles() : [desktop.SaveFile(remote)]);
        if (dropped != null && paths.Any(path => !Path.IsPathFullyQualified(path) || path.StartsWith(@"\") ||
            path.StartsWith("//") || !SafeName.Valid(Path.GetFileName(path)))) throw new InvalidDataException();
        if (jobs.Count + paths.Length > 500) throw new InvalidDataException();
        return paths.Select(path =>
        {
            var key = Guid.NewGuid();
            var name = remote ?? Path.GetFileName(path);
            jobs[key] = new Job(remote == null,folder,path,name,remote == null ? null : LocalTargetState.Read(path));
            return new { key, name };
        }).ToArray();
    }

    public void Control(Guid key, string action)
    {
        if (!jobs.TryGetValue(key,out var job)) return;
        lock (job.Gate)
        {
            switch (action)
            {
                case "pause": job.Pause.Pause(); break;
                case "resume": job.Pause.Resume(); break;
                case "cancel": job.Cancellation?.Cancel(); break;
                case "dismiss" when job.Cancellation == null: jobs.TryRemove(key,out _); break;
            }
        }
    }

    public async Task Run(RemoteFiles files, Guid key, string name, bool replace,
        Action<long,long> progress,CancellationToken lifetime)
    {
        if (!jobs.TryGetValue(key,out var job)) throw new InvalidOperationException();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        lock (job.Gate)
        {
            if (job.Cancellation != null || !jobs.ContainsKey(key)) throw new InvalidOperationException();
            job.Cancellation = stop;
        }
        try
        {
            await slots.WaitAsync(stop.Token);
            try
            {
                await Task.Run(async () =>
                {
                    progress(0,0);
                    if (job.Upload)
                        await files.Upload(job.Local,progress,stop.Token,job.Pause,job.Folder,name,replace,job.Checkpoint);
                    else
                        await files.Download(job.Name,job.Local,progress,stop.Token,job.Pause,job.Folder,job.TargetState,job.Checkpoint);
                },stop.Token);
                jobs.TryRemove(key,out _);
            }
            finally { slots.Release(); }
        }
        finally
        {
            lock (job.Gate)
            {
                job.Pause.Resume();
                job.Cancellation = null;
            }
        }
    }
}
