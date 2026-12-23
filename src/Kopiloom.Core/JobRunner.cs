using System.IO.Hashing;
using System.Threading.Channels;

namespace Kopiloom.Core;

/// <summary>Runs one job from the journal until it finishes, is paused, or the disk fills up.</summary>
/// <remarks>
/// The journal records a step only after the step is on disk, and a step that destroys data
/// (deleting a source file) starts only after the record of the step before it is committed.
/// After any interruption, <see cref="RunAsync"/> on the same job finds a state it can finish from.
/// </remarks>
public sealed class JobRunner : IDisposable
{
    public const string PartSuffix = ".kopiloom-part";

    const FileAttributes CopiedAttributes = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System
        | FileAttributes.Archive | FileAttributes.NotContentIndexed;

    readonly Journal journal;
    readonly JobRecord job;
    readonly EngineSettings settings;
    readonly JournalWriter writer;
    readonly LargeFileCopier large;
    readonly CancellationTokenSource stop = new();
    readonly NetworkGate gate;
    readonly Channel<ItemRecord> queue = Channel.CreateUnbounded<ItemRecord>();
    readonly Dictionary<(int, string), ItemRecord> byKey = [];
    readonly List<ItemRecord> dirs = [];
    readonly HashSet<string> createdDirs = new(StringComparer.OrdinalIgnoreCase);
    readonly Lock sync = new();
    long nextId;
    int outstanding;
    int scanDone;
    volatile bool diskFull;
    SimulatedCrashException? crash;

    public JobProgress Progress { get; } = new();

    public long JobId => job.Id;

    public JobRunner(Journal journal, long jobId, EngineSettings? settings = null)
    {
        this.journal = journal;
        this.settings = settings ?? new EngineSettings();
        job = journal.GetJob(jobId) ?? throw new ArgumentException($"There is no job {jobId} in the journal.", nameof(jobId));
        writer = new JournalWriter(journal);
        large = new LargeFileCopier(this.settings);
        gate = new NetworkGate(this.settings, Progress, Roots, stop.Token);
    }

    /// <summary>Paths that must answer for the job to go on: each source, and the drive or share of the
    /// destination, which exists before the destination folder is created.</summary>
    IEnumerable<string> Roots() =>
        job.Sources.Where(s => s.Rename != RenameState.Renamed && !movedAway.Contains(s.Index)).Select(s => s.Path)
            .Append(Path.GetPathRoot(job.Destination) ?? job.Destination);

    /// <summary>Sources of a move that an earlier run already finished and deleted, before recording all of it.</summary>
    readonly HashSet<int> movedAway = [];

    /// <returns>The state the job is left in.</returns>
    /// <exception cref="SimulatedCrashException">A test crash point was hit; nothing more was written.</exception>
    public async Task<JobState> RunAsync(CancellationToken cancel)
    {
        using var lockHandle = AcquireJobLock();
        using var link = cancel.Register(stop.Cancel);
        try
        {
            return await RunLockedAsync(stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && crash is null)
        {
            await writer.Flush().ConfigureAwait(false);
            journal.SetJobState(job.Id, JobState.Paused);
            return JobState.Paused;
        }
    }

    async Task<JobState> RunLockedAsync(CancellationToken ct)
    {
        journal.SetJobState(job.Id, JobState.Active);
        Validate();

        nextId = journal.MaxItemId(job.Id);
        foreach (var item in journal.LoadItems(job.Id))
        {
            byKey[(item.SourceIndex, item.Rel)] = item;
            Progress.Load(item);
            if (item.IsDir) dirs.Add(item);
            else if (!item.IsFinal) Enqueue(item);
        }
        Progress.ScanComplete = job.ScanComplete;
        FindMovedAwaySources();

        await WaitForRootsAsync(ct).ConfigureAwait(false);
        Directory.CreateDirectory(job.Destination);
        if (job.Operation == Operation.Move)
            await RenameWherePossibleAsync().ConfigureAwait(false);

        var workers = Enumerable.Range(0, Math.Max(1, job.Options.Workers)).Select(_ => Task.Run(() => WorkerAsync(ct))).ToList();
        var scan = Task.Run(() => ScanAsync(ct));
        var all = workers.Append(scan).ToList();
        try { await Task.WhenAll(all).ConfigureAwait(false); }
        catch { }

        if (crash is not null) throw crash;

        var fault = all.Where(t => t.IsFaulted).Select(t => t.Exception!.InnerException!).FirstOrDefault(e => e is not OperationCanceledException);
        if (fault is not null || diskFull || ct.IsCancellationRequested)
        {
            await writer.Flush().ConfigureAwait(false);
            var paused = diskFull ? JobState.PausedDiskFull : JobState.Paused;
            journal.SetJobState(job.Id, paused);
            if (fault is not null) throw fault;
            return paused;
        }

        // A move deletes source folders next. Every record before that point, the end of the scan above all, must be
        // durable first: a run that resumes with the scan unfinished would look for folders that are already gone.
        await writer.Flush().ConfigureAwait(false);
        FinishDirectories();
        await writer.Flush().ConfigureAwait(false);
        var final = Progress.FailedItems > 0 ? JobState.DoneWithErrors : JobState.Done;
        journal.SetJobState(job.Id, final);
        return final;
    }

    IDisposable AcquireJobLock()
    {
        string name = $@"Local\Kopiloom-job-{(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(journal.Path):x8}-{job.Id}";
        var semaphore = new Semaphore(1, 1, name);
        if (!semaphore.WaitOne(0))
        {
            semaphore.Dispose();
            throw new InvalidOperationException($"Job {job.Id} is already running in another process.");
        }
        return new Releaser(semaphore);
    }

    sealed class Releaser(Semaphore semaphore) : IDisposable
    {
        public void Dispose()
        {
            semaphore.Release();
            semaphore.Dispose();
        }
    }

    void Validate()
    {
        foreach (var source in job.Sources)
        {
            if (IsInside(job.Destination, source.Path))
                throw new InvalidOperationException($"The destination {job.Destination} is inside the source {source.Path}.");
            if (string.Equals(Path.Combine(job.Destination, source.Leaf), source.Path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{source.Path} is already in {job.Destination}.");
        }
    }

    static bool IsInside(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>A move source that is gone, while the folder holding it can be reached, with the scan finished and no
    /// file of it left to copy, was deleted by an earlier run: waiting for it to come back would wait forever.</summary>
    void FindMovedAwaySources()
    {
        if (job.Operation != Operation.Move || !job.ScanComplete) return;
        foreach (var source in job.Sources)
        {
            if (settings.IsReachable(source.Path)) continue;
            string? parent = Path.GetDirectoryName(source.Path.TrimEnd('\\'));
            if (parent is null || !settings.IsReachable(parent)) continue;
            bool workLeft = byKey.Values.Any(i => i.SourceIndex == source.Index && !i.IsDir && i.State is ItemState.Pending or ItemState.Copying);
            if (!workLeft) movedAway.Add(source.Index);
        }
    }

    async Task WaitForRootsAsync(CancellationToken ct)
    {
        if (gate.FirstUnreachable() is null) return;
        gate.ReportUnreachable();
        await gate.WaitAsync(ct).ConfigureAwait(false);
    }

    // ---- Paths ----

    static string SourcePath(JobSource source, ItemRecord item) =>
        item.Rel.Length == 0 ? source.Path : Path.Combine(source.Path, item.Rel);

    string TargetPath(JobSource source, ItemRecord item) => TargetPath(job, source, item);

    static string TargetPath(JobRecord job, JobSource source, ItemRecord item)
    {
        string root = Path.Combine(job.Destination, source.Leaf);
        string target = item.Rel.Length == 0 ? root : Path.Combine(root, item.Rel);
        return item.TargetName is null ? target : Path.Combine(Path.GetDirectoryName(target)!, item.TargetName);
    }

    /// <summary>Marks a job that is not running as cancelled and deletes its part files.
    /// Files already finished stay where they are.</summary>
    public static void Cancel(Journal journal, long jobId)
    {
        var job = journal.GetJob(jobId) ?? throw new ArgumentException($"There is no job {jobId} in the journal.", nameof(jobId));
        foreach (var item in journal.LoadItems(jobId).Where(i => !i.IsDir && !i.IsFinal))
            TryDelete(TargetPath(job, job.Sources[item.SourceIndex], item) + PartSuffix);
        journal.SetJobState(jobId, JobState.Cancelled);
    }

    string Display(ItemRecord item)
    {
        string leaf = job.Sources[item.SourceIndex].Leaf;
        return item.Rel.Length == 0 ? leaf : leaf + "\\" + item.Rel;
    }

    // ---- Moving by rename ----

    async Task RenameWherePossibleAsync()
    {
        foreach (var source in job.Sources)
        {
            if (source.Rename is RenameState.Renamed or RenameState.NotPossible) continue;
            string target = Path.Combine(job.Destination, source.Leaf);
            bool sourceThere = Scanner.Stat(source.Path) is not null;
            bool targetThere = Scanner.Stat(target) is not null;

            if (source.Rename == RenameState.Renaming)
            {
                if (!sourceThere && targetThere) await SetRenameAsync(source, RenameState.Renamed).ConfigureAwait(false);
                else if (sourceThere && !targetThere) await RenameAsync(source, target).ConfigureAwait(false);
                else await SetRenameAsync(source, RenameState.NotPossible).ConfigureAwait(false);
                continue;
            }

            bool possible = settings.AllowRename && sourceThere && !targetThere
                && !byKey.Keys.Any(k => k.Item1 == source.Index)
                && Native.VolumeOf(source.Path) is { } a && Native.VolumeOf(job.Destination) is { } b
                && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            if (possible) await RenameAsync(source, target).ConfigureAwait(false);
            else await SetRenameAsync(source, RenameState.NotPossible).ConfigureAwait(false);
        }
    }

    async Task RenameAsync(JobSource source, string target)
    {
        await SetRenameAsync(source, RenameState.Renaming).ConfigureAwait(false);
        try
        {
            Native.Rename(source.Path, target, replace: false);
            await SetRenameAsync(source, RenameState.Renamed).ConfigureAwait(false);
        }
        catch (IOException)
        {
            await SetRenameAsync(source, RenameState.NotPossible).ConfigureAwait(false);
        }
    }

    Task SetRenameAsync(JobSource source, RenameState state)
    {
        source.Rename = state;
        return writer.Execute((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE job_sources SET rename_state = $state WHERE job_id = $job AND idx = $idx";
            cmd.Parameters.AddWithValue("$state", (int)state);
            cmd.Parameters.AddWithValue("$job", job.Id);
            cmd.Parameters.AddWithValue("$idx", source.Index);
            cmd.ExecuteNonQuery();
        }, urgent: true);
    }

    // ---- Scanning ----

    async Task ScanAsync(CancellationToken ct)
    {
        try
        {
            if (!job.ScanComplete)
            {
                foreach (var source in job.Sources.Where(s => s.Rename != RenameState.Renamed))
                    await ScanSourceAsync(source, ct).ConfigureAwait(false);
                _ = writer.Execute((c, tx) =>
                {
                    using var cmd = c.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "UPDATE jobs SET scan_complete = 1 WHERE id = $job";
                    cmd.Parameters.AddWithValue("$job", job.Id);
                    cmd.ExecuteNonQuery();
                });
                Progress.ScanComplete = true;
            }
        }
        finally
        {
            Interlocked.Exchange(ref scanDone, 1);
            if (Volatile.Read(ref outstanding) == 0) queue.Writer.TryComplete();
        }
    }

    async Task ScanSourceAsync(JobSource source, CancellationToken ct)
    {
        ScanEntry? root;
        while ((root = Scanner.Stat(source.Path)) is null)
        {
            gate.ReportUnreachable();
            await gate.WaitAsync(ct).ConfigureAwait(false);
            await Task.Delay(settings.ProbeMinDelay, ct).ConfigureAwait(false);
        }

        if (!root.Value.IsDir)
        {
            Add(source, "", root.Value);
            return;
        }

        var rootItem = Add(source, "", root.Value);
        var stack = new Stack<(string Rel, ItemRecord Item)>();
        stack.Push(("", rootItem));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (rel, dirItem) = stack.Pop();
            List<ScanEntry> entries;
            try
            {
                entries = Scanner.List(SourcePath(source, dirItem));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                int code = Win32Errors.CodeOf(e);
                if (Win32Errors.IsNetwork(code) || gate.FirstUnreachable() is not null)
                {
                    gate.ReportUnreachable();
                    await gate.WaitAsync(ct).ConfigureAwait(false);
                    stack.Push((rel, dirItem));
                    continue;
                }
                Fail(dirItem, $"Could not list this folder: {e.Message}");
                Progress.Finished(dirItem);
                continue;
            }

            foreach (var entry in entries)
            {
                string childRel = rel.Length == 0 ? entry.Name : rel + "\\" + entry.Name;
                if (entry.IsDir && entry.IsReparsePoint)
                    Add(source, childRel, entry, ItemState.Skipped, "A junction or symbolic link to a folder; not followed.");
                else if (entry.IsDir)
                    stack.Push((childRel, Add(source, childRel, entry)));
                else
                    Add(source, childRel, entry);
            }
        }
    }

    ItemRecord Add(JobSource source, string rel, ScanEntry entry, ItemState state = ItemState.Pending, string? note = null)
    {
        if (byKey.TryGetValue((source.Index, rel), out var existing)) return existing;
        var item = new ItemRecord
        {
            Id = Interlocked.Increment(ref nextId),
            SourceIndex = source.Index,
            Rel = rel,
            IsDir = entry.IsDir,
            Size = entry.Size,
            LastWriteTicks = entry.LastWriteTicks,
            CreationTicks = entry.CreationTicks,
            Attributes = entry.Attributes,
            State = state,
            Note = note,
        };
        byKey[(source.Index, rel)] = item;
        _ = writer.Insert(job.Id, item);
        if (item.IsDir)
        {
            lock (sync) dirs.Add(item);
        }
        else
        {
            Progress.AddTotal(1, item.Size);
            if (state == ItemState.Pending) Enqueue(item);
            else Progress.Finished(item);
        }
        return item;
    }

    // ---- Workers ----

    void Enqueue(ItemRecord item)
    {
        Interlocked.Increment(ref outstanding);
        queue.Writer.TryWrite(item);
    }

    void Finish(ItemRecord item)
    {
        Progress.Finished(item);
        if (Interlocked.Decrement(ref outstanding) == 0 && Volatile.Read(ref scanDone) == 1)
            queue.Writer.TryComplete();
    }

    async Task WorkerAsync(CancellationToken ct)
    {
        await foreach (var item in queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            // ReadAllAsync looks at the token only when the queue is empty, and while a large folder is being
            // counted it rarely is: without this a pause would wait for every file found so far to be copied.
            // Items still queued stay pending in the journal, so the next run picks them up.
            ct.ThrowIfCancellationRequested();
            await gate.WaitAsync(ct).ConfigureAwait(false);
            Progress.SetCurrent(item.Id, Display(item));
            try
            {
                await ProcessFileAsync(item, ct).ConfigureAwait(false);
                Finish(item);
            }
            catch (SimulatedCrashException e)
            {
                crash ??= e;
                writer.Abandon();
                stop.Cancel();
                throw;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (ParkedException) { }
            catch (Exception e)
            {
                HandleFailure(item, e, ct);
            }
            finally
            {
                Progress.ClearCurrent(item.Id);
            }
        }
    }

    void HandleFailure(ItemRecord item, Exception e, CancellationToken ct)
    {
        int code = Win32Errors.CodeOf(e);
        if (Win32Errors.IsNetwork(code) || (Win32Errors.IsNotFound(code) && gate.FirstUnreachable() is not null))
        {
            gate.ReportUnreachable();
            queue.Writer.TryWrite(item);
            return;
        }

        if (Win32Errors.IsDiskFull(code))
        {
            long free = Native.FreeBytes(job.Destination) ?? 0;
            Progress.DiskFullNeeds = Math.Max(0, Progress.TotalBytes - Progress.DoneBytes - free);
            diskFull = true;
            stop.Cancel();
            return;
        }

        bool permanent = code == Win32Errors.SymlinkClassDisabled;
        item.Attempts++;
        item.Error = permanent ? LinkNotFollowed(SourcePath(job.Sources[item.SourceIndex], item)) : e.Message;
        if (!permanent && item.Attempts < settings.MaxAttempts)
        {
            _ = writer.Update(item);
            _ = RetryLaterAsync(item, ct);
            return;
        }

        item.State = ItemState.Failed;
        TryDelete(PartOf(item));
        _ = writer.Update(item);
        Finish(item);
    }

    static string LinkNotFollowed(string path)
    {
        string? target = null;
        try { target = new FileInfo(path).LinkTarget; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        string where = path.StartsWith(@"\\", StringComparison.Ordinal) && path.Split('\\', StringSplitOptions.RemoveEmptyEntries) is [var host, ..]
            ? $" on {host}" : "";
        string to = target is null ? "" : $" that points to {target}";
        return $"This is a symbolic link{where}{to}. Windows on this PC is set not to follow links stored on another PC, "
             + "so there is nothing to copy and retrying won't help. Skip it, or copy the file it points to.";
    }

    async Task RetryLaterAsync(ItemRecord item, CancellationToken ct)
    {
        try { await Task.Delay(settings.RetryDelay * item.Attempts, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        queue.Writer.TryWrite(item);
    }

    string PartOf(ItemRecord item) => TargetPath(job.Sources[item.SourceIndex], item) + PartSuffix;

    void Crash(CrashPoint point, ItemRecord item) => settings.Crash?.Hit(point, item);

    // ---- Conflicts the user decides ----

    /// <summary>Files set aside until the user chooses; they stay pending in the journal, so a later run asks again.</summary>
    readonly Dictionary<long, ItemRecord> parked = [];
    /// <summary>The user's choice for single files; for every file, the job's policy changes instead.</summary>
    readonly Dictionary<long, ConflictPolicy> decisions = [];

    sealed class ParkedException : Exception;

    ConflictPolicy PolicyFor(ItemRecord item)
    {
        lock (sync) return decisions.TryGetValue(item.Id, out var chosen) ? chosen : job.Options.Conflict;
    }

    /// <summary>Sets a conflicting file aside and asks the user. The file still counts as outstanding, so the job waits for
    /// the answer once every other file is done.</summary>
    void Park(ItemRecord item, string src, string dst, long size, long lastWrite, FileInfo existing)
    {
        lock (sync)
        {
            if (job.Options.Conflict != ConflictPolicy.Prompt)
            {
                // The user chose for every file while this one was being looked at.
                queue.Writer.TryWrite(item);
                throw new ParkedException();
            }
            parked[item.Id] = item;
        }
        Progress.AddConflict(new ConflictInfo(item.Id, Display(item), dst, size, lastWrite, existing.Length, existing.LastWriteTimeUtc.Ticks));
        throw new ParkedException();
    }

    /// <summary>Applies the user's choice to one waiting file, or to every waiting and later conflict of this job.</summary>
    /// <returns>The number of files sent back to the workers.</returns>
    public int Resolve(long? itemId, ConflictPolicy choice, bool forAll)
    {
        if (choice is not (ConflictPolicy.Skip or ConflictPolicy.Overwrite or ConflictPolicy.OverwriteIfOlder or ConflictPolicy.KeepBoth))
            throw new ArgumentException("Choose to skip, replace or keep both.", nameof(choice));
        List<ItemRecord> ready;
        lock (sync)
        {
            if (forAll)
            {
                job.Options = job.Options with { Conflict = choice };
                ready = [.. parked.Values];
                parked.Clear();
            }
            else
            {
                if (itemId is not { } id || !parked.Remove(id, out var item))
                    throw new InvalidOperationException("That file is no longer waiting for a choice.");
                decisions[id] = choice;
                ready = [item];
            }
        }
        if (forAll)
            _ = writer.Execute((c, tx) =>
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE jobs SET conflict = $conflict WHERE id = $job";
                cmd.Parameters.AddWithValue("$conflict", (int)choice);
                cmd.Parameters.AddWithValue("$job", job.Id);
                cmd.ExecuteNonQuery();
            }, urgent: true);
        foreach (var item in ready)
        {
            Progress.RemoveConflict(item.Id);
            queue.Writer.TryWrite(item);
        }
        return ready.Count;
    }

    // ---- One file ----

    async Task ProcessFileAsync(ItemRecord item, CancellationToken ct)
    {
        var source = job.Sources[item.SourceIndex];
        string src = SourcePath(source, item);

        if (item.State is ItemState.Pending or ItemState.Copying)
        {
            await CopyToPlacedAsync(item, source, src, ct).ConfigureAwait(false);
            if (item.IsFinal) return;
        }

        if (item.State == ItemState.Placed && job.Options.Verify)
        {
            await VerifyAsync(item, src, TargetPath(source, item), ct).ConfigureAwait(false);
            if (item.State is ItemState.Pending) throw new IOException("The copy at the destination did not match the source; it will be copied again.");
        }

        if (item.State is ItemState.Placed or ItemState.Verified)
        {
            if (job.Operation == Operation.Move)
            {
                DeleteSource(item, source, src);
            }
            else
            {
                item.State = ItemState.Done;
                _ = writer.Update(item);
            }
        }
    }

    async Task CopyToPlacedAsync(ItemRecord item, JobSource source, string src, CancellationToken ct)
    {
        string dst = TargetPath(source, item);
        string part = dst + PartSuffix;
        var info = new FileInfo(src);

        if (!info.Exists)
        {
            if (gate.FirstUnreachable() is not null)
                throw new IOException("The source cannot be reached.", unchecked((int)0x80070000) | Win32Errors.BadNetPath);
            if (item.State == ItemState.Copying && !File.Exists(part) && Matches(dst, item.Size, item.LastWriteTicks))
            {
                await MarkPlacedAsync(item).ConfigureAwait(false);
                return;
            }
            TryDelete(part);
            Fail(item, "The source file no longer exists.");
            return;
        }

        long size = info.Length, lastWrite = info.LastWriteTimeUtc.Ticks;

        if (item.State == ItemState.Copying && !File.Exists(part) && File.Exists(dst))
        {
            if (size == item.Size && lastWrite == item.LastWriteTicks && Matches(dst, size, lastWrite))
            {
                await MarkPlacedAsync(item).ConfigureAwait(false);
                return;
            }
            item.Durable = 0;
        }

        if (item.State == ItemState.Pending)
        {
            if (Directory.Exists(dst))
            {
                Fail(item, "A folder with this name is already at the destination.");
                return;
            }
            var existing = new FileInfo(dst);
            if (existing.Exists)
            {
                if (existing.Length == size && existing.LastWriteTimeUtc.Ticks == lastWrite)
                {
                    if (job.Operation == Operation.Move)
                    {
                        await MarkPlacedAsync(item).ConfigureAwait(false);
                    }
                    else
                    {
                        item.State = ItemState.Skipped;
                        item.Note = ItemNotes.AlreadyThere;
                        _ = writer.Update(item);
                    }
                    return;
                }
                switch (PolicyFor(item))
                {
                    case ConflictPolicy.Prompt:
                        Park(item, src, dst, size, lastWrite, existing);
                        return;
                    case ConflictPolicy.LeaveFailed:
                        Fail(item, "A different file with this name is already at the destination.");
                        return;
                    case ConflictPolicy.Skip:
                        Skip(item, "A different file with this name was already at the destination; it was kept.");
                        return;
                    case ConflictPolicy.OverwriteIfOlder when existing.LastWriteTimeUtc.Ticks >= lastWrite:
                        Skip(item, "The file at the destination is the same age or newer; it was kept.");
                        return;
                    case ConflictPolicy.KeepBoth:
                        item.TargetName = FreeName(dst);
                        dst = TargetPath(source, item);
                        part = dst + PartSuffix;
                        break;
                }
            }
        }

        if (size != item.Size || lastWrite != item.LastWriteTicks)
        {
            item.Size = size;
            item.LastWriteTicks = lastWrite;
            item.Durable = 0;
        }
        item.CreationTicks = info.CreationTimeUtc.Ticks;
        item.Attributes = info.Attributes;
        item.State = ItemState.Copying;
        _ = writer.Update(item);
        EnsureDirectory(Path.GetDirectoryName(dst)!);

        bool isLarge = false;
        for (int changes = 0; ; changes++)
        {
            isLarge = item.Size >= settings.LargeFileThreshold;
            try
            {
                if (isLarge) await CopyLargeAsync(item, src, part, ct).ConfigureAwait(false);
                else CopySmall(item, src, part);
            }
            catch (SourceChangedException) when (changes + 1 < settings.MaxChangedRetries)
            {
                Restart(item, info);
                continue;
            }

            info.Refresh();
            if (info.Exists && (info.Length != item.Size || info.LastWriteTimeUtc.Ticks != item.LastWriteTicks))
            {
                if (changes + 1 < settings.MaxChangedRetries)
                {
                    Restart(item, info);
                    continue;
                }
                if (job.Operation == Operation.Move)
                {
                    TryDelete(part);
                    Fail(item, "The source file kept changing while it was copied, so it was not moved.");
                    return;
                }
                item.Note = ItemNotes.SourceChanged;
            }
            break;
        }

        if (isLarge) File.SetAttributes(part, Copied(item.Attributes));

        Crash(CrashPoint.BeforeRename, item);
        bool replace = PolicyFor(item) is ConflictPolicy.Overwrite or ConflictPolicy.OverwriteIfOlder;
        if (replace && File.Exists(dst)) ClearReadOnly(dst);
        Native.Rename(part, dst, replace);
        Crash(CrashPoint.AfterRename, item);
        await MarkPlacedAsync(item).ConfigureAwait(false);
        Crash(CrashPoint.AfterPlacedRecord, item);
    }

    void Restart(ItemRecord item, FileInfo info)
    {
        info.Refresh();
        item.Size = info.Exists ? info.Length : item.Size;
        item.LastWriteTicks = info.Exists ? info.LastWriteTimeUtc.Ticks : item.LastWriteTicks;
        item.Durable = 0;
        Progress.SetFileBytes(item, 0);
        _ = writer.Update(item);
    }

    async Task CopyLargeAsync(ItemRecord item, string src, string part, CancellationToken ct)
    {
        long start = item.Durable > 0 && File.Exists(part) && new FileInfo(part).Length >= item.Durable ? item.Durable : 0;
        if (start == 0) TryDelete(part);
        item.Durable = start;
        Progress.SetFileBytes(item, start);
        await large.CopyAsync(src, part, item.Size, start,
            new DateTime(item.CreationTicks, DateTimeKind.Utc), new DateTime(item.LastWriteTicks, DateTimeKind.Utc),
            async durable =>
            {
                item.Durable = durable;
                await writer.Update(item, urgent: true).ConfigureAwait(false);
                Crash(CrashPoint.AfterCheckpoint, item);
            },
            n => Progress.AddFileBytes(item, n), ct).ConfigureAwait(false);
    }

    void CopySmall(ItemRecord item, string src, string part)
    {
        TryDelete(part);
        Progress.SetFileBytes(item, 0);
        File.Copy(src, part, overwrite: false);
        File.SetCreationTimeUtc(part, new DateTime(item.CreationTicks, DateTimeKind.Utc));
        Progress.AddFileBytes(item, item.Size);
    }

    async Task MarkPlacedAsync(ItemRecord item)
    {
        item.State = ItemState.Placed;
        item.Durable = 0;
        var record = writer.Update(item, urgent: job.Operation == Operation.Move);
        if (job.Operation == Operation.Move) await record.ConfigureAwait(false);
    }

    async Task VerifyAsync(ItemRecord item, string src, string dst, CancellationToken ct)
    {
        if (!File.Exists(src)) return;
        if (await HashAsync(src, ct).ConfigureAwait(false) == await HashAsync(dst, ct).ConfigureAwait(false))
        {
            item.State = ItemState.Verified;
            var record = writer.Update(item, urgent: job.Operation == Operation.Move);
            if (job.Operation == Operation.Move) await record.ConfigureAwait(false);
            return;
        }
        ClearReadOnly(dst);
        File.Delete(dst);
        item.State = ItemState.Pending;
        item.Durable = 0;
        Progress.SetFileBytes(item, 0);
    }

    static async Task<ulong> HashAsync(string path, CancellationToken ct)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = new XxHash3();
        await hash.AppendAsync(stream, ct).ConfigureAwait(false);
        return hash.GetCurrentHashAsUInt64();
    }

    void DeleteSource(ItemRecord item, JobSource source, string src)
    {
        var info = new FileInfo(src);
        if (!info.Exists)
        {
            if (gate.FirstUnreachable() is not null)
                throw new IOException("The source cannot be reached.", unchecked((int)0x80070000) | Win32Errors.BadNetPath);
        }
        else if (info.Length != item.Size || info.LastWriteTimeUtc.Ticks != item.LastWriteTicks)
        {
            string dst = TargetPath(source, item);
            ClearReadOnly(dst);
            File.Delete(dst);
            item.State = ItemState.Pending;
            item.Durable = 0;
            Progress.SetFileBytes(item, 0);
            _ = writer.Update(item);
            throw new IOException("The source file changed after it was copied; it will be copied again.");
        }
        else
        {
            ClearReadOnly(src);
            File.Delete(src);
            Crash(CrashPoint.AfterSourceDelete, item);
        }
        item.State = ItemState.Done;
        _ = writer.Update(item);
    }

    void Fail(ItemRecord item, string error)
    {
        item.State = ItemState.Failed;
        item.Error = error;
        _ = writer.Update(item);
    }

    void Skip(ItemRecord item, string note)
    {
        item.State = ItemState.Skipped;
        item.Note = note;
        _ = writer.Update(item);
    }

    // ---- Directories ----

    /// <summary>Creates every directory, then sets their times and attributes; for a move, removes
    /// source directories that are left empty, deepest first.</summary>
    void FinishDirectories()
    {
        List<ItemRecord> todo;
        lock (sync) todo = [.. dirs.Where(d => d.State == ItemState.Pending).OrderBy(d => Depth(d.Rel))];

        foreach (var dir in todo)
        {
            try { Directory.CreateDirectory(TargetPath(job.Sources[dir.SourceIndex], dir)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Fail(dir, e.Message); Progress.Finished(dir); }
        }

        foreach (var dir in todo.Where(d => d.State == ItemState.Pending).Reverse())
        {
            var source = job.Sources[dir.SourceIndex];
            string target = TargetPath(source, dir);
            try
            {
                Directory.SetCreationTimeUtc(target, new DateTime(dir.CreationTicks, DateTimeKind.Utc));
                Directory.SetLastWriteTimeUtc(target, new DateTime(dir.LastWriteTicks, DateTimeKind.Utc));
                if ((dir.Attributes & CopiedAttributes) is var a && a != 0) File.SetAttributes(target, a);
                if (job.Operation == Operation.Move)
                {
                    try { Directory.Delete(SourcePath(source, dir), recursive: false); }
                    // An earlier run deleted it and stopped before recording that. The folder holding the source
                    // still being there shows the share is reachable and the folder really is gone.
                    catch (DirectoryNotFoundException) when (Directory.Exists(System.IO.Path.GetDirectoryName(source.Path.TrimEnd('\\')))) { }
                    catch (IOException) when (Directory.Exists(SourcePath(source, dir)))
                    {
                        dir.Note = ItemNotes.FolderKept;
                    }
                }
                dir.State = ItemState.Done;
                _ = writer.Update(dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Fail(dir, e.Message);
                Progress.Finished(dir);
            }
        }
    }

    static int Depth(string rel) => rel.Length == 0 ? 0 : rel.Count(c => c == '\\') + 1;

    // ---- Helpers ----

    void EnsureDirectory(string directory)
    {
        lock (sync)
            if (createdDirs.Contains(directory)) return;
        Directory.CreateDirectory(directory);
        lock (sync) createdDirs.Add(directory);
    }

    static bool Matches(string path, long size, long lastWriteTicks)
    {
        var info = new FileInfo(path);
        return info.Exists && info.Length == size && info.LastWriteTimeUtc.Ticks == lastWriteTicks;
    }

    static FileAttributes Copied(FileAttributes attributes) =>
        (attributes & CopiedAttributes) is var a && a == 0 ? FileAttributes.Normal : a;

    static string FreeName(string path)
    {
        string directory = Path.GetDirectoryName(path)!;
        string name = Path.GetFileNameWithoutExtension(path);
        string extension = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            string candidate = Path.Combine(directory, $"{name} ({i}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate) && !File.Exists(candidate + PartSuffix))
                return Path.GetFileName(candidate);
        }
    }

    static void ClearReadOnly(string path)
    {
        var info = new FileInfo(path);
        if (info.Exists && info.IsReadOnly) info.IsReadOnly = false;
    }

    static void TryDelete(string path)
    {
        try
        {
            ClearReadOnly(path);
            File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        writer.Dispose();
        large.Dispose();
        stop.Dispose();
    }
}
