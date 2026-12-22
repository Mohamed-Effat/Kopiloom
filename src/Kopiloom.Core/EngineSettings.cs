namespace Kopiloom.Core;

/// <summary>Tuning and test hooks for <see cref="JobRunner"/>. None of it is stored with the job.</summary>
public sealed record EngineSettings
{
    /// <summary>Files at or above this size use the resumable pipeline; smaller ones restart after an interruption.</summary>
    public long LargeFileThreshold { get; init; } = 16L << 20;

    /// <remarks>Unbuffered writes need sizes and offsets that are multiples of the sector size;
    /// 4096 covers both 512-byte and 4K-sector disks.</remarks>
    public int ChunkSize { get; init; } = 4 << 20;

    /// <summary>Reads kept in flight ahead of the write.</summary>
    public int ReadAhead { get; init; } = 4;

    public long CheckpointBytes { get; init; } = 64L << 20;
    public TimeSpan CheckpointInterval { get; init; } = TimeSpan.FromSeconds(5);

    public int MaxAttempts { get; init; } = 3;
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Times a file is copied again when its source changes during the copy.</summary>
    public int MaxChangedRetries { get; init; } = 3;

    public TimeSpan ProbeMinDelay { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan ProbeMaxDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Lets a move within one volume rename the source instead of copying it.</summary>
    public bool AllowRename { get; init; } = true;

    /// <summary>Tells whether a source or destination root can be reached. Tests replace it.</summary>
    public Func<string, bool> IsReachable { get; init; } = path => Directory.Exists(path) || File.Exists(path);

    /// <summary>Test hook that throws <see cref="SimulatedCrashException"/> at chosen points.</summary>
    public ICrashPoints? Crash { get; init; }
}

public enum CrashPoint
{
    AfterCheckpoint,
    BeforeRename,
    AfterRename,
    AfterPlacedRecord,
    AfterSourceDelete,
}

public interface ICrashPoints
{
    void Hit(CrashPoint point, ItemRecord item);
}

/// <summary>Stands for the process dying. <see cref="JobRunner"/> stops at once and drops journal
/// records that are not yet committed.</summary>
public sealed class SimulatedCrashException(CrashPoint point) : Exception($"Simulated crash at {point}")
{
    public CrashPoint Point { get; } = point;
}
