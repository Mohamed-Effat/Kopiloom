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
        public Task Task { get; set; } = Task.CompletedTask;
    }

    readonly Journal journal;
    readonly KeepAwake keepAwake;
    readonly EngineSettings settings;
    readonly Lock sync = new();
    readonly Dictionary<long, Running> running = [];
    readonly List<long> queued = [];
    readonly Dictionary<long, string> errors = [];
    readonly Dictionary<long, JobProgress> idleProgress = [];
    readonly Dictionary<long, DateTime> finishedAt = [];
    readonly Timer speedTimer;

    public JobManager(Journal journal, KeepAwake keepAwake, EngineSettings settings)
    {
        this.journal = journal;
        this.keepAwake = keepAwake;
        this.settings = settings;
        speedTimer = new Timer(_ => SampleSpeeds(), null, 250, 250);
    }

    public int RunningCount { get { lock (sync) return running.Count; } }

    public double TotalSpeed { get { lock (sync) return running.Values.Sum(r => r.Speed); } }

    void SampleSpeeds()
    {
        lock (sync)
            foreach (var r in running.Values)
                r.Speed = r.Meter.Sample(r.Runner.Progress.TransferredBytes);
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

        var spec = new JobSpec(Snapshots.FromProtocol(request.Operation), sources, Path.GetFullPath(request.Destination), new JobOptions
        {
            Workers = request.Workers ?? (sources.Any(s => s.StartsWith(@"\\", StringComparison.Ordinal)) ? 8 : 4),
            Verify = request.Verify,
            Conflict = Snapshots.FromProtocol(request.Conflict),
        });

        long id;
        bool continued;
        lock (sync)
        {
            var existing = journal.FindUnfinished(spec);
            continued = existing is not null;
            id = existing?.Id ?? journal.CreateJob(spec);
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
            idleProgress.Remove(id);
        }
        var job = journal.GetJob(id) ?? throw new ArgumentException($"There is no job {id}.");
        if (!job.IsUnfinished) throw new InvalidOperationException($"Job {id} is already finished.");
        JobRunner.Cancel(journal, id);
        lock (sync) finishedAt[id] = DateTime.UtcNow;
        Log.Write($"Job {id}: cancelled.");
    }

    public void Retry(long id, JobConflict? conflict)
    {
        lock (sync)
            if (running.ContainsKey(id)) throw new InvalidOperationException($"Job {id} is running; retry it when it has finished.");
        if (journal.GetJob(id) is null) throw new ArgumentException($"There is no job {id}.");
        int count = journal.ResetFailed(id, conflict is { } c ? Snapshots.FromProtocol(c) : null);
        Log.Write($"Job {id}: retrying {count} failed item(s).");
        lock (sync) idleProgress.Remove(id);
        Enqueue(id);
    }

    /// <summary>Stops every running job and waits for each to save its state.</summary>
    /// <param name="keepActive">Leaves the jobs marked as running, so the next start resumes them.</param>
    public async Task StopAllAsync(bool keepActive)
    {
        Task[] tasks;
        lock (sync)
        {
            queued.Clear();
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
                var keys = KeysOf(job);
                if (running.Values.Any(r => r.Keys.Overlaps(keys))) continue;
                queued.Remove(id);
                idleProgress.Remove(id);
                StartRunner(job, keys);
            }
            keepAwake.Set(running.Count > 0);
        }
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

    public List<JobInfo> List()
    {
        lock (sync)
            return [.. journal.ListJobs().Select(j => Snapshots.Info(j, StatusLocked(j)))];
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
                list.Add(Snapshots.Create(job, progress, StatusLocked(job), 0, errors.GetValueOrDefault(job.Id)));
            }
            return list;
        }
    }

    public void Dispose() => speedTimer.Dispose();
}
