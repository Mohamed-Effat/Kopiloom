using Kopiloom.Core;

namespace Kopiloom.Core.Tests;

/// <summary>A fresh folder under %TEMP%\kopiloom-tests, deleted when the test ends.</summary>
public sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "kopiloom-tests", Guid.NewGuid().ToString("N")[..12]);

    public TempFolder() => Directory.CreateDirectory(Path);

    public string Sub(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        var all = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 };
        // A recursive delete fails with access denied on a junction, while deleting the junction alone works.
        foreach (var link in new DirectoryInfo(Path).EnumerateDirectories("*", all).Where(d => d.Attributes.HasFlag(FileAttributes.ReparsePoint)).ToList())
            link.Delete();
        foreach (var file in Directory.EnumerateFiles(Path, "*", all))
            File.SetAttributes(file, FileAttributes.Normal);
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { }
    }
}

public sealed record FileFacts(long Size, long LastWriteTicks, string Hash, FileAttributes Attributes);

public static class Tree
{
    /// <summary>Writes a file of the given size with content that depends on the path and the seed.</summary>
    public static string Write(string root, string rel, int size, int seed = 0, DateTime? lastWriteUtc = null)
    {
        string path = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = new byte[size];
        new Random(HashCode.Combine(rel, seed)).NextBytes(bytes);
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, lastWriteUtc ?? new DateTime(2024, 5, 1, 12, 0, 0, DateTimeKind.Utc).AddMinutes(rel.Length));
        return path;
    }

    /// <summary>Small files, files over the test large-file threshold (one of them not a multiple of the sector size),
    /// nested and empty folders, and read-only and hidden files.</summary>
    public static void Mixed(string root)
    {
        Write(root, "a.txt", 100);
        Write(root, "empty.bin", 0);
        Write(root, @"sub\b.dat", 70_000);
        Write(root, @"sub\deep\deeper\c.bin", 3_000);
        Write(root, @"big\large1.bin", 1 << 20);
        Write(root, @"big\large2.bin", (1 << 20) + 1234);
        Directory.CreateDirectory(Path.Combine(root, @"empty folder\inner"));
        File.SetAttributes(Write(root, "readonly.txt", 10), FileAttributes.ReadOnly);
        File.SetAttributes(Write(root, @"sub\hidden.txt", 10), FileAttributes.Hidden);
    }

    public static Dictionary<string, FileFacts> Snapshot(string root)
    {
        var facts = new Dictionary<string, FileFacts>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
        {
            string rel = Path.GetRelativePath(root, file.FullName);
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file.FullName)));
            facts[rel] = new FileFacts(file.Length, file.LastWriteTimeUtc.Ticks, hash, file.Attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden));
        }
        return facts;
    }

    public static List<string> Directories(string root) =>
        [.. Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).Select(d => Path.GetRelativePath(root, d)).Order(StringComparer.OrdinalIgnoreCase)];

    public static void AssertSame(Dictionary<string, FileFacts> expected, string root)
    {
        var actual = Snapshot(root);
        Assert.Equal(expected.Keys.Order(StringComparer.OrdinalIgnoreCase), actual.Keys.Order(StringComparer.OrdinalIgnoreCase));
        foreach (var (rel, facts) in expected)
            Assert.True(facts == actual[rel], $"{rel}: expected {facts}, got {actual[rel]}");
    }
}

/// <summary>Throws <see cref="SimulatedCrashException"/> the first time the chosen point is reached
/// for a matching item, after skipping <paramref name="skip"/> matches.</summary>
public sealed class CrashAt(CrashPoint point, Func<ItemRecord, bool>? when = null, int skip = 0) : ICrashPoints
{
    int seen;

    public bool Fired { get; private set; }

    public void Hit(CrashPoint p, ItemRecord item)
    {
        if (p != point || Fired || (when is not null && !when(item))) return;
        if (seen++ < skip) return;
        Fired = true;
        throw new SimulatedCrashException(p);
    }
}

/// <summary>Runs an action at the chosen point, once.</summary>
public sealed class ActAt(CrashPoint point, Action<ItemRecord> action, int skip = 0) : ICrashPoints
{
    int seen;
    bool done;

    public void Hit(CrashPoint p, ItemRecord item)
    {
        if (p != point || done || seen++ < skip) return;
        done = true;
        action(item);
    }
}

public static class Engine
{
    /// <summary>Small sizes so a 1 MB file is "large", with a checkpoint every 128 KB.</summary>
    public static EngineSettings Settings(ICrashPoints? crash = null, bool allowRename = true, Func<string, bool>? reachable = null)
    {
        var settings = new EngineSettings
        {
            LargeFileThreshold = 256 * 1024,
            ChunkSize = 64 * 1024,
            CheckpointBytes = 128 * 1024,
            CheckpointInterval = TimeSpan.FromHours(1),
            RetryDelay = TimeSpan.FromMilliseconds(10),
            ProbeMinDelay = TimeSpan.FromMilliseconds(10),
            ProbeMaxDelay = TimeSpan.FromMilliseconds(50),
            AllowRename = allowRename,
            Crash = crash,
        };
        return reachable is null ? settings : settings with { IsReachable = reachable };
    }

    public static JobSpec Spec(Operation op, string source, string destination, ConflictPolicy conflict = ConflictPolicy.LeaveFailed, int workers = 1, bool verify = false) =>
        new(op, [source], destination, new JobOptions { Workers = workers, Conflict = conflict, Verify = verify });

    public static async Task<(JobState State, JobProgress Progress)> Run(Journal journal, long jobId, EngineSettings? settings = null)
    {
        using var runner = new JobRunner(journal, jobId, settings ?? Settings());
        var state = await runner.RunAsync(CancellationToken.None);
        return (state, runner.Progress);
    }

    public static async Task CrashRun(Journal journal, long jobId, EngineSettings settings)
    {
        using var runner = new JobRunner(journal, jobId, settings);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => runner.RunAsync(CancellationToken.None));
    }
}
