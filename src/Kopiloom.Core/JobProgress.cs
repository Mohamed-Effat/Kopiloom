using System.Collections.Concurrent;

namespace Kopiloom.Core;

/// <summary>Live counters for a running job, safe to read from any thread.</summary>
public sealed class JobProgress
{
    long totalFiles, totalBytes, doneFiles, doneBytes, failedItems, skippedFiles, transferredBytes;
    readonly ConcurrentDictionary<long, long> countedBytes = new();
    readonly ConcurrentDictionary<long, string> current = new();

    public long TotalFiles => Interlocked.Read(ref totalFiles);
    public long TotalBytes => Interlocked.Read(ref totalBytes);

    /// <summary>Files finished, including skipped ones.</summary>
    public long DoneFiles => Interlocked.Read(ref doneFiles);

    /// <summary>Bytes finished, counted as they are written.</summary>
    public long DoneBytes => Interlocked.Read(ref doneBytes);

    public long FailedItems => Interlocked.Read(ref failedItems);
    public long SkippedFiles => Interlocked.Read(ref skippedFiles);

    /// <summary>Bytes written by this run only, for working out the speed.</summary>
    public long TransferredBytes => Interlocked.Read(ref transferredBytes);

    public bool ScanComplete { get; internal set; }

    /// <summary>The root that cannot be reached while the job waits for the network; otherwise null.</summary>
    public string? WaitingFor { get; internal set; }

    /// <summary>Bytes still needed at the destination when the job paused because the disk is full.</summary>
    public long? DiskFullNeeds { get; internal set; }

    /// <summary>Files being copied right now, shown as source name and relative path.</summary>
    public IReadOnlyCollection<string> Current => [.. current.Values];

    readonly ConcurrentDictionary<long, ConflictInfo> conflicts = new();

    /// <summary>Files waiting for the user to choose, oldest first.</summary>
    public IReadOnlyList<ConflictInfo> Conflicts => [.. conflicts.Values.OrderBy(c => c.ItemId)];

    public int ConflictCount => conflicts.Count;

    internal void AddConflict(ConflictInfo conflict) => conflicts[conflict.ItemId] = conflict;

    internal void RemoveConflict(long itemId) => conflicts.TryRemove(itemId, out _);

    internal void AddTotal(long files, long bytes)
    {
        Interlocked.Add(ref totalFiles, files);
        Interlocked.Add(ref totalBytes, bytes);
    }

    internal void Load(ItemRecord item)
    {
        if (item.IsDir)
        {
            if (item.State == ItemState.Failed) Interlocked.Increment(ref failedItems);
            return;
        }
        AddTotal(1, item.Size);
        switch (item.State)
        {
            case ItemState.Done:
                Interlocked.Increment(ref doneFiles);
                Interlocked.Add(ref doneBytes, item.Size);
                break;
            case ItemState.Skipped:
                Interlocked.Increment(ref doneFiles);
                Interlocked.Increment(ref skippedFiles);
                Interlocked.Add(ref doneBytes, item.Size);
                break;
            case ItemState.Failed:
                Interlocked.Increment(ref failedItems);
                break;
            case ItemState.Copying when item.Durable > 0:
                countedBytes[item.Id] = item.Durable;
                Interlocked.Add(ref doneBytes, item.Durable);
                break;
        }
    }

    /// <summary>Sets how many bytes of an unfinished file count as done, such as 0 when it starts again.</summary>
    internal void SetFileBytes(ItemRecord item, long bytes)
    {
        long before = countedBytes.TryGetValue(item.Id, out long b) ? b : 0;
        countedBytes[item.Id] = bytes;
        Interlocked.Add(ref doneBytes, bytes - before);
    }

    internal void AddFileBytes(ItemRecord item, long bytes)
    {
        countedBytes.AddOrUpdate(item.Id, bytes, (_, b) => b + bytes);
        Interlocked.Add(ref doneBytes, bytes);
        Interlocked.Add(ref transferredBytes, bytes);
    }

    internal void Finished(ItemRecord item)
    {
        long counted = countedBytes.TryRemove(item.Id, out long b) ? b : 0;
        if (item.IsDir)
        {
            if (item.State == ItemState.Failed) Interlocked.Increment(ref failedItems);
            return;
        }
        switch (item.State)
        {
            case ItemState.Failed:
                Interlocked.Add(ref doneBytes, -counted);
                Interlocked.Increment(ref failedItems);
                break;
            case ItemState.Skipped:
                Interlocked.Add(ref doneBytes, item.Size - counted);
                Interlocked.Increment(ref doneFiles);
                Interlocked.Increment(ref skippedFiles);
                break;
            default:
                Interlocked.Add(ref doneBytes, item.Size - counted);
                Interlocked.Increment(ref doneFiles);
                break;
        }
    }

    internal void SetCurrent(long id, string name) => current[id] = name;

    internal void ClearCurrent(long id) => current.TryRemove(id, out _);
}

/// <summary>Holds every worker while a source or destination root is out of reach, and probes it with backoff.</summary>
sealed class NetworkGate(EngineSettings settings, JobProgress progress, Func<IEnumerable<string>> roots, CancellationToken stop)
{
    readonly Lock sync = new();
    TaskCompletionSource? closed;

    public Task WaitAsync(CancellationToken ct)
    {
        TaskCompletionSource? c;
        lock (sync) c = closed;
        return c is null ? Task.CompletedTask : c.Task.WaitAsync(ct);
    }

    public string? FirstUnreachable() => roots().FirstOrDefault(r => !settings.IsReachable(r));

    public void ReportUnreachable()
    {
        lock (sync)
        {
            if (closed is not null) return;
            closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        _ = Task.Run(ProbeAsync);
    }

    async Task ProbeAsync()
    {
        var delay = settings.ProbeMinDelay;
        try
        {
            while (true)
            {
                string? unreachable = FirstUnreachable();
                if (unreachable is null) break;
                progress.WaitingFor = unreachable;
                await Task.Delay(delay, stop).ConfigureAwait(false);
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, settings.ProbeMaxDelay.Ticks));
            }
        }
        catch (OperationCanceledException) { }
        TaskCompletionSource? c;
        lock (sync)
        {
            c = closed;
            closed = null;
        }
        progress.WaitingFor = null;
        if (stop.IsCancellationRequested) c?.TrySetCanceled(stop);
        else c?.TrySetResult();
    }
}
