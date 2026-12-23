using Kopiloom.Core;
using Kopiloom.Protocol;

namespace Kopiloom.Agent;

/// <summary>Runs jobs from the journal: one <see cref="JobRunner"/> per running job, with jobs that share
/// a disk or a server queued one after another.</summary>
sealed class JobManager : IDisposable
{
    enum StopReason { None, Pause, Cancel, Shutdown }

    sealed class Running(JobRecord job, JobRunner runner, HashSet<string> keys)
    {
        public JobRecord Job { get; } = job;
        public JobRunner Runner { get; } = runner;
        public HashSet<string> Keys { get; } = keys;
        public CancellationTokenSource Stop { get; } = new();
        public SpeedMeter Meter { get; } = new(TimeSpan.FromSeconds(10));
        public double Speed { get; set; }
        public StopReason Reason { get; set; }

        /// <summary>The app was opened for this run's first conflict.</summary>
        public bool AskedAboutConflicts { get; set; }
        public Task Task { get; set; } = Task.CompletedTask;
    }

    readonly Journal journal;
    readonly JournalQueries queries;
    readonly KeepAwake keepAwake;
    readonly EngineSettings settings;
    readonly AgentSettings userSettings;
    readonly Action<string> startApp;
    readonly Lock sync = new();
    readonly Dictionary<long, Running> running = [];
    readonly List<long> queued = [];
    readonly Dictionary<long, string> errors = [];
    readonly Dictionary<long, JobProgress> idleProgress = [];
    readonly Dictionary<long, DateTime> finishedAt = [];
    /// <summary>Jobs added with "Add to queue", and the jobs each must wait for.</summary>
    readonly Dictionary<long, HashSet<long>> waitsFor = [];
    /// <summary>Totals of finished jobs, which change only when a job is retried, skipped or removed.</summary>
    readonly Dictionary<long, ItemTotals> finishedTotals = [];
    readonly Timer speedTimer;

    /// <param name="startApp">Starts <c>Kopiloom.exe</c> with the given arguments.</param>
    public JobManager(Journal journal, JournalQueries queries, KeepAwake keepAwake, EngineSettings settings, AgentSettings userSettings,
        Action<string> startApp)
    {
        this.startApp = startApp;
        this.journal = journal;
        this.queries = queries;
        this.keepAwake = keepAwake;
        this.settings = settings;
        this.userSettings = userSettings;
        userSettings.Changed += () => { lock (sync) UpdateKeepAwakeLocked(); };
        speedTimer = new Timer(_ => SampleSpeeds(), null, 250, 250);
    }

    void UpdateKeepAwakeLocked() => keepAwake.Set(running.Count > 0 && userSettings.Current.KeepAwake);

    public int RunningCount { get { lock (sync) return running.Count; } }

    public double TotalSpeed { get { lock (sync) return running.Values.Sum(r => r.Speed); } }

    void SampleSpeeds()
    {
        var ask = new List<long>();
        lock (sync)
            foreach (var r in running.Values)
            {
                r.Speed = r.Meter.Sample(r.Runner.Progress.TransferredBytes);
                if (!r.AskedAboutConflicts && r.Runner.Progress.ConflictCount > 0)
                {
                    r.AskedAboutConflicts = true;
                    ask.Add(r.Job.Id);
                }
            }
        // A job started from Explorer or the command line may have no window showing it, and a file waits for an answer.
        foreach (long id in ask) startApp($"--show {id}");
    }

    public void ResolveConflict(ResolveConflictRequest request)
    {
        JobRunner runner;
        lock (sync)
            runner = running.TryGetValue(request.JobId, out var r) ? r.Runner
                : throw new InvalidOperationException($"Job {request.JobId} is not running, so it has no file waiting for a choice.");
        int count = runner.Resolve(request.ItemId, Snapshots.FromProtocol(request.Choice), request.ForAll);
        Log.Write($"Job {request.JobId}: {request.Choice} chosen for {count} file(s){(request.ForAll ? " and later conflicts" : "")}.");
    }

    /// <summary>Queues every job that was running when the agent last stopped.</summary>
    public void ResumeInterrupted()
    {
        foreach (var job in journal.ListJobs().Where(j => j.State == JobState.Active))
        {
            Log.Write($"Job {job.Id}: resuming after an interruption.");
            Enqueue(job.Id);
        }
    }

    public StartJobResponse Start(StartJobRequest request)
    {
        if (request.Sources.Count == 0) throw new ArgumentException("Give at least one source.");
        var sources = request.Sources.Select(Path.GetFullPath).ToList();
        foreach (var source in sources)
            if (!File.Exists(source) && !Directory.Exists(source))
                throw new ArgumentException($"Source not found: {source}");

        var defaults = userSettings.Current;
        var spec = new JobSpec(Snapshots.FromProtocol(request.Operation), sources, Path.GetFullPath(request.Destination), new JobOptions
        {
            Workers = request.Workers ?? defaults.DefaultWorkers ?? (sources.Any(s => s.StartsWith(@"\\", StringComparison.Ordinal)) ? 8 : 4),
            Verify = request.Verify ?? defaults.VerifyByDefault,
            Conflict = Snapshots.FromProtocol(request.Conflict ?? defaults.DefaultConflict),
        });

        long id;
        bool continued;
        lock (sync)
        {
            var existing = journal.FindUnfinished(spec);
            continued = existing is not null;
            id = existing?.Id ?? journal.CreateJob(spec);
            if (request.AfterOthers && !running.ContainsKey(id) && !queued.Contains(id))
                waitsFor[id] = [.. running.Keys.Concat(queued).Where(other => other != id)];
        }
        Log.Write($"Job {id}: {(continued ? "continued" : "created")}, {spec.Operation} {string.Join(", ", sources)} to {spec.Destination}.");
        Enqueue(id);
        return new StartJobResponse(id, continued);
    }

    /// <param name="interruptedOnly">With no id, only jobs left running by the last stop that have not resumed yet.</param>
    public void Pause(long? id, bool interruptedOnly = false)
    {
        lock (sync)
        {
            if (!(id is null && interruptedOnly))
            {
                foreach (var r in running.Values.Where(r => id is null || r.Job.Id == id))
                {
                    r.Reason = StopReason.Pause;
                    r.Stop.Cancel();
                }
                foreach (long q in queued.Where(q => id is null || q == id).ToList())
                {
                    queued.Remove(q);
                    waitsFor.Remove(q);
                    journal.SetJobState(q, JobState.Paused);
                    idleProgress.Remove(q);
                }
            }
            foreach (var job in journal.ListJobs().Where(j => j.State == JobState.Active && (id is null || j.Id == id)
                                                               && !running.ContainsKey(j.Id) && !queued.Contains(j.Id)))
            {
                journal.SetJobState(job.Id, JobState.Paused);
                idleProgress.Remove(job.Id);
                Log.Write($"Job {job.Id}: interrupted job paused by the user.");
            }
        }
    }

    /// <inheritdoc cref="Pause"/>
    public void Resume(long? id, bool interruptedOnly = false)
    {
        var ids = id is { } one ? [one]
            : journal.ListJobs().Where(j => interruptedOnly ? j.State == JobState.Active : j.IsUnfinished).Select(j => j.Id).ToList();
        foreach (long job in ids)
        {
            var record = journal.GetJob(job) ?? throw new ArgumentException($"There is no job {job}.");
            if (!record.IsUnfinished) throw new InvalidOperationException($"Job {job} is already finished.");
            Enqueue(job);
        }
    }

    public void Cancel(long id)
    {
        lock (sync)
        {
            if (running.TryGetValue(id, out var r))
            {
                r.Reason = StopReason.Cancel;
                r.Stop.Cancel();
                return;
            }
            queued.Remove(id);
            waitsFor.Remove(id);
            idleProgress.Remove(id);
        }
        var job = journal.GetJob(id) ?? throw new ArgumentException($"There is no job {id}.");
        if (!job.IsUnfinished) throw new InvalidOperationException($"Job {id} is already finished.");
        JobRunner.Cancel(journal, id);
        lock (sync) finishedAt[id] = DateTime.UtcNow;
        Log.Write($"Job {id}: cancelled.");
    }

    public void Retry(long id, JobConflict? conflict, IReadOnlyList<long>? itemIds = null)
    {
        EnsureNotRunning(id, "retry");
        int count = journal.ResetFailed(id, conflict is { } c ? Snapshots.FromProtocol(c) : null, itemIds);
        Log.Write($"Job {id}: retrying {count} failed item(s).");
        Rerun(id);
    }

    public void Skip(long id, IReadOnlyList<long>? itemIds)
    {
        EnsureNotRunning(id, "skip files of");
        int count = journal.SkipFailed(id, itemIds);
        Log.Write($"Job {id}: skipped {count} failed item(s).");
        Rerun(id);
    }

    void EnsureNotRunning(long id, string action)
    {
        lock (sync)
            if (running.ContainsKey(id)) throw new InvalidOperationException($"Job {id} is running; {action} it when it has finished or is paused.");
        if (journal.GetJob(id) is null) throw new ArgumentException($"There is no job {id}.");
    }

    void Rerun(long id)
    {
        lock (sync)
        {
            idleProgress.Remove(id);
            finishedTotals.Remove(id);
            finishedAt.Remove(id);
        }
        Enqueue(id);
    }

    /// <summary>Deletes finished jobs from the journal.</summary>
    public int Remove(IReadOnlyList<long> ids)
    {
        int count = journal.RemoveFinished(ids);
        lock (sync)
            foreach (long id in ids)
            {
                finishedTotals.Remove(id);
                finishedAt.Remove(id);
            }
        Log.Write($"Removed {count} finished job(s) from the list.");
        return count;
    }

    /// <summary>Stops every running job and waits for each to save its state.</summary>
    /// <param name="keepActive">Leaves the jobs marked as running, so the next start resumes them.</param>
    public async Task StopAllAsync(bool keepActive)
    {
        Task[] tasks;
        lock (sync)
        {
            queued.Clear();
            waitsFor.Clear();
            foreach (var r in running.Values)
            {
                r.Reason = keepActive ? StopReason.Shutdown : StopReason.Pause;
                r.Stop.Cancel();
            }
            tasks = [.. running.Values.Select(r => r.Task)];
        }
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
    }

    void Enqueue(long id)
    {
        lock (sync)
        {
            if (running.ContainsKey(id) || queued.Contains(id)) return;
            errors.Remove(id);
            queued.Add(id);
        }
        Schedule();
    }

    void Schedule()
    {
        lock (sync)
        {
            foreach (long id in queued.ToList())
            {
                var job = journal.GetJob(id);
                if (job is null || !job.IsUnfinished)
                {
                    queued.Remove(id);
                    continue;
                }
                if (BlockerLocked(id, job) is not null) continue;
                queued.Remove(id);
                waitsFor.Remove(id);
                var keys = KeysOf(job);
                idleProgress.Remove(id);
                StartRunner(job, keys);
            }
            UpdateKeepAwakeLocked();
        }
    }

    /// <summary>The job a queued job waits for: an earlier job it was queued after, or a running job on the same disk or server.</summary>
    long? BlockerLocked(long id, JobRecord job)
    {
        if (waitsFor.TryGetValue(id, out var before))
        {
            before.RemoveWhere(other => !running.ContainsKey(other) && !queued.Contains(other));
            if (before.Count > 0) return before.Min();
        }
        var keys = KeysOf(job);
        return running.Values.FirstOrDefault(r => r.Keys.Overlaps(keys))?.Job.Id;
    }

    static HashSet<string> KeysOf(JobRecord job)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in job.Sources.Select(s => s.Path).Append(job.Destination))
        {
            try { keys.Add(Disks.KeyOf(path)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { keys.Add("path:" + path); }
        }
        return keys;
    }

    void StartRunner(JobRecord job, HashSet<string> keys)
    {
        JobRunner runner;
        try
        {
            runner = new JobRunner(journal, job.Id, settings);
        }
        catch (Exception e)
        {
            errors[job.Id] = e.Message;
            Log.Write($"Job {job.Id}: could not start: {e.Message}");
            return;
        }
        var r = new Running(job, runner, keys);
        running[job.Id] = r;
        Log.Write($"Job {job.Id}: started.");
        r.Task = Task.Run(async () =>
        {
            JobState? state = null;
            string? error = null;
            try
            {
                state = await runner.RunAsync(r.Stop.Token).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                error = e.Message;
                Log.Write($"Job {job.Id}: stopped by an error: {e}");
            }
            Finished(r, state, error);
        });
    }

    void Finished(Running r, JobState? state, string? error)
    {
        long id = r.Job.Id;
        lock (sync)
        {
            running.Remove(id);
            idleProgress.Remove(id);
            if (r.Reason == StopReason.Cancel || state is JobState.Done or JobState.DoneWithErrors) finishedAt[id] = DateTime.UtcNow;
        }
        r.Runner.Dispose();
        r.Stop.Dispose();

        try
        {
            switch (r.Reason)
            {
                case StopReason.Cancel:
                    JobRunner.Cancel(journal, id);
                    Log.Write($"Job {id}: cancelled.");
                    break;
                case StopReason.Shutdown when state is not (JobState.Done or JobState.DoneWithErrors):
                    journal.SetJobState(id, JobState.Active);
                    Log.Write($"Job {id}: stopped for shutdown; it resumes at the next start.");
                    break;
                default:
                    if (error is not null)
                    {
                        lock (sync) errors[id] = error;
                        journal.SetJobState(id, JobState.Paused);
                    }
                    Log.Write($"Job {id}: {state?.ToString() ?? "paused after an error"}.");
                    break;
            }
        }
        catch (Exception e)
        {
            Log.Write($"Job {id}: could not record how it stopped: {e.Message}");
        }
        Schedule();
    }

    bool RecentlyFinishedLocked(long id) =>
        finishedAt.TryGetValue(id, out var at) && DateTime.UtcNow - at < TimeSpan.FromMinutes(1);

    public bool HasInterrupted => journal.ListJobs().Any(j => j.State == JobState.Active);

    public List<FailedItem> Errors(long id) => Snapshots.Errors(journal, id);

    /// <summary>Every job in the journal, with its file and byte counts.</summary>
    public List<JobInfo> List()
    {
        var jobs = journal.ListJobs();
        Dictionary<long, ItemTotals>? all = null;
        bool needQuery;
        lock (sync) needQuery = jobs.Any(j => !running.ContainsKey(j.Id) && (j.IsUnfinished || !finishedTotals.ContainsKey(j.Id)));
        // Outside the lock: on a large journal the query takes a moment.
        if (needQuery) all = queries.AllTotals();

        lock (sync)
            return [.. jobs.Select(j =>
            {
                ItemTotals totals;
                if (running.TryGetValue(j.Id, out var r)) totals = Snapshots.Totals(r.Runner.Progress);
                else if (!j.IsUnfinished && finishedTotals.TryGetValue(j.Id, out var cached)) totals = cached;
                else
                {
                    totals = all?.GetValueOrDefault(j.Id) ?? ItemTotals.Empty;
                    if (!j.IsUnfinished) finishedTotals[j.Id] = totals;
                }
                return Snapshots.Info(j, StatusLocked(j), totals);
            })];
    }

    public JobDetails Details(long id)
    {
        var job = journal.GetJob(id) ?? throw new ArgumentException($"There is no job {id}.");
        JobInfo info;
        lock (sync)
            info = running.TryGetValue(id, out var r)
                ? Snapshots.Info(job, JobStatus.Running, Snapshots.Totals(r.Runner.Progress))
                : Snapshots.Info(job, StatusLocked(job), queries.Totals(id));
        return Snapshots.Details(job, info, queries);
    }

    public ItemsResponse Items(ListItemsRequest request)
    {
        var job = journal.GetJob(request.JobId) ?? throw new ArgumentException($"There is no job {request.JobId}.");
        var (items, total) = queries.Items(job.Id, Snapshots.FromProtocol(request.Filter), request.Search,
            Math.Max(0, request.Offset), Math.Clamp(request.Limit, 1, 5000));
        return new ItemsResponse([.. items.Select(i => Snapshots.ToProtocol(job, i))], total);
    }

    JobStatus StatusLocked(JobRecord job) =>
        running.ContainsKey(job.Id) ? JobStatus.Running
        : queued.Contains(job.Id) ? JobStatus.Queued
        : Snapshots.StatusOf(job.State);

    /// <summary>One job, or every unfinished job when <paramref name="id"/> is null.</summary>
    public List<JobSnapshot> GetSnapshots(long? id)
    {
        lock (sync)
        {
            var jobs = id is { } one
                ? journal.GetJob(one) is { } found ? [found] : []
                : journal.ListJobs().Where(j => j.IsUnfinished || running.ContainsKey(j.Id) || RecentlyFinishedLocked(j.Id)).ToList();
            var list = new List<JobSnapshot>(jobs.Count);
            foreach (var job in jobs)
            {
                if (running.TryGetValue(job.Id, out var r))
                {
                    list.Add(Snapshots.Create(r.Job, r.Runner.Progress, JobStatus.Running, r.Speed));
                    continue;
                }
                if (!idleProgress.TryGetValue(job.Id, out var progress))
                    idleProgress[job.Id] = progress = Snapshots.ProgressFromJournal(journal, job.Id);
                var status = StatusLocked(job);
                list.Add(Snapshots.Create(job, progress, status, 0, errors.GetValueOrDefault(job.Id)) with
                {
                    QueuedBehind = status == JobStatus.Queued ? BlockerLocked(job.Id, job) : null,
                    AfterOthers = waitsFor.ContainsKey(job.Id),
                });
            }
            return list;
        }
    }

    public void Dispose() => speedTimer.Dispose();
}
