using System.Globalization;
using System.Text;
using Kopiloom.Core;

namespace Kopiloom.Cli;

static class Program
{
    const string Usage = """
        Kopiloom: copy and move files and folders, resuming after interruptions.

          kopiloom copy <source>... <destination> [options]   Copy into the destination folder
          kopiloom move <source>... <destination> [options]   Move into the destination folder
          kopiloom jobs                                        List jobs
          kopiloom resume <job>                                Continue an unfinished job
          kopiloom retry <job> [--conflict <policy>]           Try a job's failed files again
          kopiloom errors <job>                                List a job's failed files

        Options:
          --workers <n>        Files copied at once (default 8 from a network share, 4 otherwise)
          --verify             Compare each copy with its source after copying
          --conflict <policy>  When the destination has a different file with the same name:
                               ask (default, leaves it failed), skip, overwrite, older, keep-both

        Each source is placed inside the destination folder. Running the same copy or move again
        continues it. Ctrl+C pauses; resume it with the same command or "kopiloom resume <job>".
        """;

    enum Exit { Done = 0, DoneWithErrors = 1, Usage = 2, Paused = 3, DiskFull = 4, Failed = 5 }

    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            return (int)(args.Length == 0 ? ShowUsage() : args[0].ToLowerInvariant() switch
            {
                "copy" => StartJob(Operation.Copy, args[1..]),
                "move" => StartJob(Operation.Move, args[1..]),
                "jobs" => ListJobs(),
                "resume" => Resume(args[1..], retry: false),
                "retry" => Resume(args[1..], retry: true),
                "errors" => ListErrors(args[1..]),
                "help" or "--help" or "-h" or "/?" => ShowUsage(Exit.Done),
                _ => ShowUsage(),
            });
        }
        catch (UsageException e)
        {
            Console.Error.WriteLine(e.Message);
            Console.Error.WriteLine("Run \"kopiloom help\" for the options.");
            return (int)Exit.Usage;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine($"kopiloom: {e.Message}");
            return (int)Exit.Failed;
        }
    }

    sealed class UsageException(string message) : Exception(message);

    static Exit ShowUsage(Exit exit = Exit.Usage)
    {
        (exit == Exit.Done ? Console.Out : Console.Error).WriteLine(Usage);
        return exit;
    }

    static Exit StartJob(Operation operation, string[] args)
    {
        var paths = new List<string>();
        int? workers = null;
        bool verify = false;
        var conflict = ConflictPolicy.Ask;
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

        var options = new JobOptions
        {
            Workers = workers ?? (sources.Any(s => s.StartsWith(@"\\", StringComparison.Ordinal)) ? 8 : 4),
            Verify = verify,
            Conflict = conflict,
        };
        var spec = new JobSpec(operation, sources, destination, options);

        using var journal = new Journal(Journal.DefaultPath);
        long id;
        if (journal.FindUnfinished(spec) is { } unfinished)
        {
            id = unfinished.Id;
            Console.WriteLine($"Continuing job {id}.");
        }
        else
        {
            id = journal.CreateJob(spec);
            Console.WriteLine($"Started job {id}: {(operation == Operation.Copy ? "copy" : "move")} {string.Join(", ", sources)} to {destination}.");
        }
        return Run(journal, id);
    }

    static ConflictPolicy ParseConflict(string value) => value.ToLowerInvariant() switch
    {
        "ask" => ConflictPolicy.Ask,
        "skip" => ConflictPolicy.Skip,
        "overwrite" => ConflictPolicy.Overwrite,
        "older" => ConflictPolicy.OverwriteIfOlder,
        "keep-both" => ConflictPolicy.KeepBoth,
        _ => throw new UsageException($"Unknown conflict policy {value}."),
    };

    static string Next(string[] args, ref int i) =>
        ++i < args.Length ? args[i] : throw new UsageException($"{args[i - 1]} needs a value.");

    static long JobIdArgument(string[] args) =>
        args.Length > 0 && long.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out long id)
            ? id : throw new UsageException("Give the job number, as \"kopiloom jobs\" lists it.");

    static Exit Resume(string[] args, bool retry)
    {
        long id = JobIdArgument(args);
        ConflictPolicy? conflict = null;
        for (int i = 1; i < args.Length; i++)
        {
            if (retry && args[i].Equals("--conflict", StringComparison.OrdinalIgnoreCase)) conflict = ParseConflict(Next(args, ref i));
            else throw new UsageException($"Unknown option {args[i]}.");
        }

        using var journal = new Journal(Journal.DefaultPath);
        var job = journal.GetJob(id) ?? throw new UsageException($"There is no job {id}.");
        if (retry)
        {
            int count = journal.ResetFailed(id, conflict);
            Console.WriteLine($"Trying {count:N0} failed item(s) of job {id} again.");
        }
        else if (!job.IsUnfinished)
        {
            Console.WriteLine($"Job {id} is already finished ({Describe(job.State)}).");
            return job.State == JobState.Done ? Exit.Done : Exit.DoneWithErrors;
        }
        return Run(journal, id);
    }

    static Exit ListJobs()
    {
        using var journal = new Journal(Journal.DefaultPath);
        var jobs = journal.ListJobs();
        if (jobs.Count == 0)
        {
            Console.WriteLine("No jobs yet.");
            return Exit.Done;
        }
        foreach (var job in jobs)
        {
            string what = job.Operation == Operation.Copy ? "copy" : "move";
            Console.WriteLine($"{job.Id,5}  {job.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}  {what}  {Describe(job.State),-22}  {string.Join(", ", job.Sources.Select(s => s.Path))} -> {job.Destination}");
        }
        return Exit.Done;
    }

    static Exit ListErrors(string[] args)
    {
        long id = JobIdArgument(args);
        using var journal = new Journal(Journal.DefaultPath);
        var job = journal.GetJob(id) ?? throw new UsageException($"There is no job {id}.");
        var failed = journal.LoadItems(id).Where(i => i.State == ItemState.Failed).ToList();
        foreach (var item in failed)
        {
            string leaf = job.Sources[item.SourceIndex].Leaf;
            Console.WriteLine($"{(item.Rel.Length == 0 ? leaf : leaf + "\\" + item.Rel)}");
            Console.WriteLine($"    {item.Error}");
        }
        Console.WriteLine($"{failed.Count:N0} failed item(s).{(failed.Count > 0 ? $" Try them again with: kopiloom retry {id}" : "")}");
        return Exit.Done;
    }

    static string Describe(JobState state) => state switch
    {
        JobState.Active => "running or interrupted",
        JobState.Paused => "paused",
        JobState.PausedDiskFull => "paused, disk full",
        JobState.Done => "done",
        JobState.DoneWithErrors => "done with errors",
        JobState.Cancelled => "cancelled",
        _ => state.ToString(),
    };

    static Exit Run(Journal journal, long id)
    {
        using var runner = new JobRunner(journal, id);
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            if (cancel.IsCancellationRequested) return;
            e.Cancel = true;
            cancel.Cancel();
        };

        var display = new ProgressDisplay(runner.Progress);
        var run = runner.RunAsync(cancel.Token);
        while (!run.Wait(500)) display.Draw(cancel.IsCancellationRequested ? "pausing" : null);
        display.Draw(null, final: true);

        var state = run.GetAwaiter().GetResult();
        var p = runner.Progress;
        switch (state)
        {
            case JobState.Done:
                Console.WriteLine($"Done: {p.DoneFiles:N0} files, {ProgressDisplay.Size(p.DoneBytes)}{(p.SkippedFiles > 0 ? $" ({p.SkippedFiles:N0} already there)" : "")}.");
                return Exit.Done;
            case JobState.DoneWithErrors:
                Console.WriteLine($"Done with errors: {p.FailedItems:N0} item(s) failed. See them with: kopiloom errors {id}");
                return Exit.DoneWithErrors;
            case JobState.PausedDiskFull:
                Console.WriteLine($"Paused: the destination disk is full. About {ProgressDisplay.Size(p.DiskFullNeeds ?? 0)} more is needed. Free some space, then run: kopiloom resume {id}");
                return Exit.DiskFull;
            default:
                Console.WriteLine($"Paused. Continue with: kopiloom resume {id}");
                return Exit.Paused;
        }
    }
}

/// <summary>Redraws one status line in a console, or prints a line every few seconds when output is redirected.</summary>
sealed class ProgressDisplay(JobProgress progress)
{
    readonly Queue<(DateTime Time, long Bytes)> samples = new();
    readonly bool redirected = Console.IsOutputRedirected;
    DateTime lastPrinted = DateTime.MinValue;
    int lastLength;

    public void Draw(string? status, bool final = false)
    {
        var now = DateTime.UtcNow;
        samples.Enqueue((now, progress.TransferredBytes));
        while (samples.Count > 2 && now - samples.Peek().Time > TimeSpan.FromSeconds(20)) samples.Dequeue();
        var (firstTime, firstBytes) = samples.Peek();
        double seconds = (now - firstTime).TotalSeconds;
        double speed = seconds > 0.5 ? (progress.TransferredBytes - firstBytes) / seconds : 0;

        long total = progress.TotalBytes, done = progress.DoneBytes;
        double fraction = total > 0 ? Math.Clamp((double)done / total, 0, 1) : 0;
        int filled = (int)(fraction * 20);
        string bar = new string('█', filled) + new string('░', 20 - filled);
        string eta = speed > 0 && progress.ScanComplete ? $"  ETA {Duration(TimeSpan.FromSeconds((total - done) / speed))}" : "";
        string scanning = progress.ScanComplete ? "" : " (still counting)";
        string waiting = progress.WaitingFor is { } w ? $"  waiting for {w}" : "";
        string failed = progress.FailedItems > 0 ? $"  {progress.FailedItems:N0} failed" : "";
        string line = $"[{bar}] {fraction * 100,5:0.0}%  {Size(done)} / {Size(total)}{scanning}  {progress.DoneFiles:N0} / {progress.TotalFiles:N0} files  {Size((long)speed)}/s{eta}{failed}{waiting}{(status is null ? "" : $"  {status}")}";

        if (redirected)
        {
            if (!final && (seconds < 1 || now - lastPrinted < TimeSpan.FromSeconds(5))) return;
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
