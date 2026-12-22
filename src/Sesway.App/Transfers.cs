using System.Collections.Concurrent;
using Sesway.Core;
using Sesway.Ssh;
using System.IO;

namespace Sesway.App;

internal sealed class Transfers
{
    private sealed record Job(bool Upload, string Folder, string Local, string Name, LocalTargetState? TargetState,bool Direct = false)
    {
        public CancellationTokenSource? Cancellation;
        public readonly object Gate = new();
        public TransferCheckpoint Checkpoint { get; } = new();
        public TransferPause Pause { get; } = new();
    }

    private readonly ConcurrentDictionary<Guid, Job> jobs = new();
    private readonly ConcurrentDictionary<Guid,string> saved = new();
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

    // Downloads that ask nothing. A null folder means "open it": the copy goes to its own folder under
    // the private one, where copies older than a day are cleared.
    public object Fetch(RemoteFiles files,string[] names,string? downloads,string opened)
    {
        if (names.Length == 0 || jobs.Count + names.Length > 500) throw new InvalidDataException();
        if (downloads == null)
        {
            if (names.Length != 1 || !SafeName.Openable(names[0])) throw new InvalidDataException();
            Sweep(opened);
            downloads = Path.Combine(opened,Guid.NewGuid().ToString("N"));
        }
        var folder = files.Directory;
        Directory.CreateDirectory(downloads);
        return names.Select(name =>
        {
            var clean = SafeName.Clean(name);
            var free = clean;
            for (var i = 1; Taken(Path.Combine(downloads,free)); i++) free = SafeName.Numbered(clean,i);
            var key = Guid.NewGuid();
            jobs[key] = new Job(false,folder,Path.Combine(downloads,free),name,null,true);
            return new { key, name, local = free };
        }).ToArray();
    }

    private bool Taken(string path) => Path.Exists(path) ||
        jobs.Values.Any(job => job.Direct && string.Equals(job.Local,path,StringComparison.OrdinalIgnoreCase));

    private static void Sweep(string opened)
    {
        if (!Directory.Exists(opened)) return;
        foreach (var copy in Directory.GetDirectories(opened))
        {
            try { if (Directory.GetCreationTimeUtc(copy) < DateTime.UtcNow.AddDays(-1)) Directory.Delete(copy,true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Still open in another app. */ }
        }
    }

    public string Saved(Guid key) => saved.TryGetValue(key,out var path) ? path : throw new FileNotFoundException();

    public void Control(Guid key, string action)
    {
        if (action == "dismiss") saved.TryRemove(key,out _);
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

    // Returns the number of entries left out of a downloaded folder.
    public async Task<int> Run(RemoteFiles files, Guid key, string name, bool replace,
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
                var skipped = await Task.Run(async () =>
                {
                    progress(0,0);
                    if (job.Direct)
                        return await files.Fetch(job.Name,job.Local,progress,stop.Token,job.Pause,job.Folder,job.Checkpoint);
                    if (job.Upload)
                        await files.Upload(job.Local,progress,stop.Token,job.Pause,job.Folder,name,replace,job.Checkpoint);
                    else
                        await files.Download(job.Name,job.Local,progress,stop.Token,job.Pause,job.Folder,job.TargetState,job.Checkpoint);
                    return 0;
                },stop.Token);
                if (!job.Upload) saved[key] = job.Local;
                jobs.TryRemove(key,out _);
                return skipped;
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
