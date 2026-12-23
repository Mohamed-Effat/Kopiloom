using System.Globalization;
using System.Text;
using Kopiloom.Core;
using Kopiloom.Protocol;

namespace Kopiloom.Cli;

static class Program
{
    const string Usage = """
        Kopiloom: copy and move files and folders, resuming after interruptions.

          kopi copy <source>... <destination> [options]   Copy into the destination folder
          kopi move <source>... <destination> [options]   Move into the destination folder
          kopi jobs                                        List jobs
          kopi watch <job>                                 Show a job's progress
          kopi pause <job|all>                             Pause a job, or every job
          kopi resume <job|all>                            Continue a paused or interrupted job
          kopi cancel <job>                                Stop a job; finished files stay
          kopi retry <job> [--conflict <policy>]           Try a job's failed files again
          kopi resolve <job> replace|skip|keep-both [--first]
                                                           Answer files that wait because the destination
                                                           has a different file with the same name; every
                                                           such file of the job, or only the first one
          kopi errors <job>                                List a job's failed files
          kopi autostart on|off                            Start Kopiloom at logon, resuming jobs
          kopi menu on|off|status                          Show or hide Kopiloom in Explorer's right-click menu
          kopi agent stop                                  Pause every job and stop the agent

        Options for copy and move:
          --workers <n>        Files copied at once (default from the settings, or 8 from a network
                               share and 4 otherwise)
          --verify             Compare each copy with its source after copying
          --conflict <policy>  When the destination has a different file with the same name:
                               ask (wait for a choice, in the Kopiloom window or kopi resolve), skip,
                               overwrite, older, keep-both, or fail (list it as failed). The default
                               comes from the settings, and is ask until changed there
          --queue              Run after every job that is running or queued now
          --detach             Return once the job has started instead of showing its progress
          --no-agent           Run the job in this window instead of the background agent

        Each source is placed inside the destination folder. Jobs run in the Kopiloom agent, so closing
        this window does not stop them; Ctrl+C only stops showing the progress. Running the same copy or
        move again continues it.
        """;

    enum Exit { Done = 0, DoneWithErrors = 1, Usage = 2, Paused = 3, DiskFull = 4, Failed = 5, StillRunning = 6 }

    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            return (int)RunAsync(args).GetAwaiter().GetResult();
        }
        catch (UsageException e)
        {
            Console.Error.WriteLine(e.Message);
            Console.Error.WriteLine("Run \"kopi help\" for the options.");
            return (int)Exit.Usage;
        }
        catch (Exception e) when (e is AgentException or IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
        {
            Console.Error.WriteLine($"kopi: {e.Message}");
            return (int)Exit.Failed;
        }
    }

    static Task<Exit> RunAsync(string[] args) => args.Length == 0 ? Task.FromResult(ShowUsage()) : args[0].ToLowerInvariant() switch
    {
        "copy" => StartJobAsync(JobOperation.Copy, args[1..]),
        "move" => StartJobAsync(JobOperation.Move, args[1..]),
        "jobs" => ListJobsAsync(),
        "watch" => WithAgent(c => WatchAsync(c, JobId(args[1..]))),
        "pause" => WithAgent(async c => { await c.RequestAsync<OkResponse>(new PauseRequest(JobIdOrAll(args[1..]))); Console.WriteLine("Paused."); return Exit.Done; }),
        "resume" => ResumeAsync(args[1..]),
        "cancel" => WithAgent(async c => { await c.RequestAsync<OkResponse>(new CancelRequest(JobId(args[1..]))); Console.WriteLine("Cancelled. Files already finished stay at the destination."); return Exit.Done; }),
        "retry" => RetryAsync(args[1..]),
        "resolve" => ResolveAsync(args[1..]),
        "errors" => WithAgent(c => ListErrorsAsync(c, JobId(args[1..]))),
        "autostart" => Task.FromResult(Autostart(args[1..])),
        "menu" => Task.FromResult(Menu(args[1..])),
        "agent" when args.Length > 1 && args[1].Equals("stop", StringComparison.OrdinalIgnoreCase) => StopAgentAsync(),
        "help" or "--help" or "-h" or "/?" => Task.FromResult(ShowUsage(Exit.Done)),
        _ => Task.FromResult(ShowUsage()),
    };

    sealed class UsageException(string message) : Exception(message);

    static Exit ShowUsage(Exit exit = Exit.Usage)
    {
        (exit == Exit.Done ? Console.Out : Console.Error).WriteLine(Usage);
        return exit;
    }

    static async Task<Exit> WithAgent(Func<AgentClient, Task<Exit>> action)
    {
        using var client = await AgentProcess.ConnectOrStartAsync();
        return await action(client);
    }

    static async Task<Exit> StartJobAsync(JobOperation operation, string[] args)
    {
        var paths = new List<string>();
        int? workers = null;
        bool? verify = null;
        bool detach = false, noAgent = false, afterOthers = false;
        JobConflict? conflict = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--workers":
                    workers = int.TryParse(Next(args, ref i), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n is >= 1 and <= 64
                        ? n : throw new UsageException("--workers takes a number from 1 to 64.");
                    break;
                case "--verify": verify = true; break;
                case "--conflict": conflict = ParseConflict(Next(args, ref i)); break;
                case "--detach": detach = true; break;
                case "--queue": afterOthers = true; break;
                case "--no-agent": noAgent = true; break;
                case "--wait": break;
                default:
                    if (args[i].StartsWith("--", StringComparison.Ordinal)) throw new UsageException($"Unknown option {args[i]}.");
                    paths.Add(args[i]);
                    break;
            }
        }
        if (paths.Count < 2) throw new UsageException($"{operation} needs at least one source and a destination.");

        var sources = paths[..^1].Select(Path.GetFullPath).ToList();
        string destination = Path.GetFullPath(paths[^1]);
        foreach (var source in sources)
            if (!File.Exists(source) && !Directory.Exists(source))
                throw new UsageException($"Source not found: {source}");

        var request = new StartJobRequest(operation, sources, destination, workers, verify, conflict, afterOthers);
        if (noAgent) return RunInProcess(request);

        using var client = await AgentProcess.ConnectOrStartAsync();
        var started = await client.RequestAsync<StartJobResponse>(request);
        Console.WriteLine(started.Continued
            ? $"Continuing job {started.JobId}."
            : $"Started job {started.JobId}: {operation.ToString().ToLowerInvariant()} {string.Join(", ", sources)} to {destination}.");
        if (detach) return Exit.Done;
        return await WatchAsync(client, started.JobId);
    }

    static JobConflict ParseConflict(string value) => value.ToLowerInvariant() switch
    {
        "ask" => JobConflict.Ask,
        "skip" => JobConflict.Skip,
        "overwrite" => JobConflict.Overwrite,
        "older" => JobConflict.OverwriteIfOlder,
        "keep-both" => JobConflict.KeepBoth,
        "fail" => JobConflict.LeaveFailed,
        _ => throw new UsageException($"Unknown conflict policy {value}."),
    };

    static string Next(string[] args, ref int i) =>
        ++i < args.Length ? args[i] : throw new UsageException($"{args[i - 1]} needs a value.");

    static long JobId(string[] args) =>
        args.Length > 0 && long.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out long id)
            ? id : throw new UsageException("Give the job number, as \"kopi jobs\" lists it.");

    static long? JobIdOrAll(string[] args) =>
        args.Length > 0 && args[0].Equals("all", StringComparison.OrdinalIgnoreCase) ? null : JobId(args);

    static async Task<Exit> ResumeAsync(string[] args)
    {
        long? id = JobIdOrAll(args);
        using var client = await AgentProcess.ConnectOrStartAsync();
        await client.RequestAsync<OkResponse>(new ResumeRequest(id));
        if (id is null)
        {
            Console.WriteLine("Resumed every unfinished job.");
            return Exit.Done;
        }
        return await WatchAsync(client, id.Value);
    }

    /// <summary>Answers the files of a job that wait because a different file of the same name is at the destination.</summary>
    static async Task<Exit> ResolveAsync(string[] args)
    {
        if (args.Length < 2) throw new UsageException("Use: kopi resolve <job> replace|skip|keep-both [--first]");
        long id = JobId(args[..1]);
        var choice = args[1].ToLowerInvariant() switch
        {
            "replace" or "overwrite" => JobConflict.Overwrite,
            "skip" => JobConflict.Skip,
            "keep-both" => JobConflict.KeepBoth,
            "older" => JobConflict.OverwriteIfOlder,
            _ => throw new UsageException($"Unknown choice {args[1]}; use replace, skip, keep-both or older."),
        };
        bool firstOnly = args.Skip(2).Any(a => a.Equals("--first", StringComparison.OrdinalIgnoreCase));
        using var client = await AgentProcess.ConnectOrStartAsync();
        long? item = null;
        if (firstOnly)
        {
            var job = await FirstSnapshotAsync(client, id);
            item = job.Conflict?.ItemId ?? throw new UsageException($"Job {id} has no file waiting for a choice.");
        }
        await client.RequestAsync<OkResponse>(new ResolveConflictRequest(id, item, choice, ForAll: !firstOnly));
        Console.WriteLine(firstOnly ? "Done for that file." : $"Done for every file of job {id} that is or will be in the way.");
        return Exit.Done;
    }

    static async Task<JobSnapshot> FirstSnapshotAsync(AgentClient client, long id)
    {
        var first = new TaskCompletionSource<JobSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Snapshot += e => { if (e.Jobs.FirstOrDefault(j => j.Id == id) is { } s) first.TrySetResult(s); };
        await client.RequestAsync<OkResponse>(new WatchRequest(id));
        return await first.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    static async Task<Exit> RetryAsync(string[] args)
    {
        long id = JobId(args);
        JobConflict? conflict = null;
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i].Equals("--conflict", StringComparison.OrdinalIgnoreCase)) conflict = ParseConflict(Next(args, ref i));
            else throw new UsageException($"Unknown option {args[i]}.");
        }
        using var client = await AgentProcess.ConnectOrStartAsync();
        await client.RequestAsync<OkResponse>(new RetryRequest(id, conflict));
        Console.WriteLine($"Trying the failed items of job {id} again.");
        return await WatchAsync(client, id);
    }

    static async Task<Exit> ListJobsAsync()
    {
        using var client = await AgentProcess.ConnectOrStartAsync();
        var jobs = (await client.RequestAsync<JobsResponse>(new ListJobsRequest())).Jobs;
        if (jobs.Count == 0)
        {
            Console.WriteLine("No jobs yet.");
            return Exit.Done;
        }
        foreach (var job in jobs)
            Console.WriteLine($"{job.Id,5}  {job.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}  {job.Operation.ToString().ToLowerInvariant(),-4}  {Describe(job.Status),-22}  {string.Join(", ", job.Sources)} -> {job.Destination}");
        return Exit.Done;
    }

    static async Task<Exit> ListErrorsAsync(AgentClient client, long id)
    {
        var items = (await client.RequestAsync<ErrorsResponse>(new GetErrorsRequest(id))).Items;
        foreach (var item in items)
        {
            Console.WriteLine(item.Path);
            Console.WriteLine($"    {item.Error}");
        }
        Console.WriteLine($"{items.Count:N0} failed item(s).{(items.Count > 0 ? $" Try them again with: kopi retry {id}" : "")}");
        return Exit.Done;
    }

    static Exit Autostart(string[] args)
    {
        bool? on = args.Length > 0 ? args[0].ToLowerInvariant() switch { "on" => true, "off" => false, _ => null } : null;
        if (on is null) throw new UsageException("Use \"kopi autostart on\" or \"kopi autostart off\".");
        AgentProcess.SetAutostart(on.Value);
        Console.WriteLine(on.Value ? $"Kopiloom starts at logon and resumes unfinished jobs ({AgentProcess.ExePath})." : "Kopiloom no longer starts at logon.");
        return Exit.Done;
    }

    /// <remarks>Changes the setting the app's Settings page shows, so the two stay in step.</remarks>
    static Exit Menu(string[] args)
    {
        string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        var settings = KopiloomSettings.Load();
        switch (mode)
        {
            case "on" or "off":
                settings.ExplorerMenu = mode == "on";
                settings.Save();
                ExplorerMenu.Apply(settings, AgentProcess.ExePath);
                break;
            case "status":
                break;
            default:
                throw new UsageException("Use \"kopi menu on\", \"kopi menu off\" or \"kopi menu status\".");
        }
        foreach (var entry in ExplorerMenu.All)
            Console.WriteLine($"{(ExplorerMenu.IsRegistered(entry, AgentProcess.ExePath) ? "shown " : "hidden")}  {ExplorerMenu.Label(entry)}");
        if (!ExplorerMenu.Matches(settings, AgentProcess.ExePath))
            Console.WriteLine($"The entries do not match the settings or point at another copy of Kopiloom. Run \"kopi menu {(settings.ExplorerMenu ? "on" : "off")}\" to set them up for {AgentProcess.ExePath}.");
        return Exit.Done;
    }

    static async Task<Exit> StopAgentAsync()
    {
        AgentClient client;
        try { client = await AgentClient.ConnectAsync(TimeSpan.FromMilliseconds(500)); }
        catch (TimeoutException)
        {
            Console.WriteLine("The agent is not running.");
            return Exit.Done;
        }
        using (client)
        {
            await client.RequestAsync<OkResponse>(new ShutdownRequest());
            await client.Disconnected.WaitAsync(TimeSpan.FromSeconds(30));
        }
        Console.WriteLine("The agent paused its jobs and stopped.");
        return Exit.Done;
    }

    static string Describe(JobStatus status) => status switch
    {
        JobStatus.Queued => "queued",
        JobStatus.Running => "running",
        JobStatus.Interrupted => "interrupted",
        JobStatus.Paused => "paused",
        JobStatus.PausedDiskFull => "paused, disk full",
        JobStatus.Done => "done",
        JobStatus.DoneWithErrors => "done with errors",
        JobStatus.Cancelled => "cancelled",
        _ => status.ToString(),
    };

    /// <summary>Shows a job's progress until it stops, or until Ctrl+C, which leaves it running.</summary>
    static async Task<Exit> WatchAsync(AgentClient client, long id)
    {
        JobSnapshot? latest = null;
        var stopped = new TaskCompletionSource<JobSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Snapshot += e =>
        {
            if (e.Jobs.FirstOrDefault(j => j.Id == id) is not { } s) return;
            Volatile.Write(ref latest, s);
            if (s.IsFinished || s.Status is JobStatus.Paused or JobStatus.PausedDiskFull) stopped.TrySetResult(s);
        };
        var detached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            detached.TrySetResult();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            await client.RequestAsync<OkResponse>(new WatchRequest(id));
            var display = new ProgressDisplay();
            while (true)
            {
                var first = await Task.WhenAny(stopped.Task, detached.Task, client.Disconnected, Task.Delay(500));
                bool ending = first == stopped.Task || first == detached.Task || first == client.Disconnected;
                if (Volatile.Read(ref latest) is { } now) display.Draw(now, final: ending);
                if (first == stopped.Task) return Outcome(await stopped.Task);
                if (first == detached.Task)
                {
                    Console.WriteLine($"Job {id} keeps running in the background. Follow it with \"kopi watch {id}\", pause it with \"kopi pause {id}\".");
                    return Exit.StillRunning;
                }
                if (first == client.Disconnected)
                {
                    Console.Error.WriteLine("The Kopiloom agent stopped. Unfinished jobs continue the next time it starts.");
                    return Exit.Failed;
                }
            }
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    static Exit Outcome(JobSnapshot s)
    {
        switch (s.Status)
        {
            case JobStatus.Done:
                Console.WriteLine($"Done: {s.DoneFiles:N0} files, {ProgressDisplay.Size(s.DoneBytes)}{(s.SkippedFiles > 0 ? $" ({s.SkippedFiles:N0} already there)" : "")}.");
                return Exit.Done;
            case JobStatus.DoneWithErrors:
                Console.WriteLine($"Done with errors: {s.FailedItems:N0} item(s) failed. See them with: kopi errors {s.Id}");
                return Exit.DoneWithErrors;
            case JobStatus.Cancelled:
                Console.WriteLine("Cancelled. Files already finished stay at the destination.");
                return Exit.Paused;
            case JobStatus.PausedDiskFull:
                Console.WriteLine($"Paused: the destination disk is full. About {ProgressDisplay.Size(s.DiskFullNeeds ?? 0)} more is needed. Free some space, then run: kopi resume {s.Id}");
                return Exit.DiskFull;
            default:
                Console.WriteLine(s.Error is null ? $"Paused. Continue with: kopi resume {s.Id}" : $"Stopped: {s.Error}");
                return s.Error is null ? Exit.Paused : Exit.Failed;
        }
    }

    /// <summary>Runs the job in this process, as Milestone 1 did; Ctrl+C pauses it.</summary>
    static Exit RunInProcess(StartJobRequest request)
    {
        var defaults = KopiloomSettings.Load();
        var spec = new JobSpec(Snapshots.FromProtocol(request.Operation), request.Sources, request.Destination, new JobOptions
        {
            Workers = request.Workers ?? defaults.DefaultWorkers ?? (request.Sources.Any(s => s.StartsWith(@"\\", StringComparison.Ordinal)) ? 8 : 4),
            Verify = request.Verify ?? defaults.VerifyByDefault,
            // Nothing could answer a question in this window, so a file in the way is listed as failed instead.
            Conflict = Snapshots.FromProtocol(request.Conflict ?? defaults.DefaultConflict) is var c && c == ConflictPolicy.Prompt ? ConflictPolicy.LeaveFailed : c,
        });
        using var journal = new Journal(Journal.DefaultPath);
        long id = journal.FindUnfinished(spec)?.Id ?? journal.CreateJob(spec);
        Console.WriteLine($"Running job {id} in this window.");

        using var runner = new JobRunner(journal, id);
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            if (cancel.IsCancellationRequested) return;
            e.Cancel = true;
            cancel.Cancel();
        };
        var job = journal.GetJob(id)!;
        var meter = new SpeedMeter(TimeSpan.FromSeconds(20));
        var display = new ProgressDisplay();
        var run = runner.RunAsync(cancel.Token);
        while (!run.Wait(500))
            display.Draw(Snapshots.Create(job, runner.Progress, JobStatus.Running, meter.Sample(runner.Progress.TransferredBytes)),
                status: cancel.IsCancellationRequested ? "pausing" : null);

        var state = run.GetAwaiter().GetResult();
        var final = Snapshots.Create(job, runner.Progress, Snapshots.StatusOf(state), 0);
        display.Draw(final, final: true);
        return Outcome(final);
    }
}

/// <summary>Redraws one status line in a console, or prints a line every few seconds when output is redirected.</summary>
sealed class ProgressDisplay
{
    readonly bool redirected = Console.IsOutputRedirected;
    readonly DateTime started = DateTime.UtcNow;
    DateTime lastPrinted = DateTime.MinValue;
    int lastLength;

    public void Draw(JobSnapshot s, string? status = null, bool final = false)
    {
        var now = DateTime.UtcNow;
        long total = s.TotalBytes, done = s.DoneBytes;
        double fraction = total > 0 ? Math.Clamp((double)done / total, 0, 1) : s.IsFinished ? 1 : 0;
        int filled = (int)(fraction * 20);
        string bar = new string('█', filled) + new string('░', 20 - filled);
        string eta = s.BytesPerSecond > 0 && s.ScanComplete ? $"  ETA {Duration(TimeSpan.FromSeconds((total - done) / s.BytesPerSecond))}" : "";
        string scanning = s.ScanComplete ? "" : " (still counting)";
        string queued = s.Status == JobStatus.Queued ? "  queued behind another job on the same disk" : "";
        string waiting = s.WaitingFor is { } w ? $"  waiting for {w}"
            : s.ConflictCount > 0 ? $"  {s.ConflictCount:N0} file(s) already at the destination: choose in the Kopiloom window or with \"kopi resolve {s.Id}\""
            : "";
        string failed = s.FailedItems > 0 ? $"  {s.FailedItems:N0} failed" : "";
        string line = $"[{bar}] {fraction * 100,5:0.0}%  {Size(done)} / {Size(total)}{scanning}  {s.DoneFiles:N0} / {s.TotalFiles:N0} files  {Size((long)s.BytesPerSecond)}/s{eta}{failed}{queued}{waiting}{(status is null ? "" : $"  {status}")}";

        if (redirected)
        {
            if (!final && (now - started < TimeSpan.FromSeconds(1) || now - lastPrinted < TimeSpan.FromSeconds(5))) return;
            lastPrinted = now;
            Console.WriteLine(line);
            return;
        }
        Console.Write("\r" + line.PadRight(lastLength));
        lastLength = line.Length;
        if (final) Console.WriteLine();
    }

    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.00} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B",
    };

    static string Duration(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : t.TotalMinutes >= 1 ? $"{t.Minutes}m {t.Seconds:00}s" : $"{t.Seconds}s";
}
