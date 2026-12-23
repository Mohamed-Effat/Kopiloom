namespace Kopiloom.Core;

public enum Operation { Copy = 0, Move = 1 }

/// <summary>What to do when the destination already has a different file with the same name.
/// A file with the same size and last-write time is always treated as already copied.</summary>
public enum ConflictPolicy
{
    /// <summary>Leave the item failed with a conflict error, for the user to retry later.</summary>
    LeaveFailed = 0,
    Skip = 1,
    Overwrite = 2,
    OverwriteIfOlder = 3,
    /// <summary>Copy under a free name such as <c>name (2).ext</c>.</summary>
    KeepBoth = 4,
    /// <summary>Set the item aside and wait for the user to choose, while the other files carry on.</summary>
    Prompt = 5,
}

/// <summary>A file waiting for the user to choose what to do about a different file of the same name at the destination.</summary>
public sealed record ConflictInfo(long ItemId, string Path, string Destination, long SourceSize, long SourceLastWriteTicks, long DestinationSize, long DestinationLastWriteTicks);

public enum JobState
{
    /// <summary>Running, or interrupted by a crash or power loss.</summary>
    Active = 0,
    Paused = 1,
    PausedDiskFull = 2,
    Done = 3,
    DoneWithErrors = 4,
    Cancelled = 5,
}

/// <remarks>Stored as integers in the journal: add values, do not renumber.</remarks>
public enum ItemState
{
    Pending = 0,
    /// <summary>Data is going into the part file; <see cref="ItemRecord.Durable"/> bytes of it are on disk.</summary>
    Copying = 1,
    /// <summary>The complete file is under its real name at the destination.</summary>
    Placed = 2,
    Verified = 3,
    /// <summary>Finished. For a move, the source file has been deleted.</summary>
    Done = 4,
    Failed = 5,
    Skipped = 6,
}

/// <remarks>Stored as integers in the journal: add values, do not renumber.</remarks>
public enum RenameState { None = 0, Renaming = 1, Renamed = 2, NotPossible = 3 }

public sealed record JobOptions
{
    public int Workers { get; init; } = 8;
    public bool Verify { get; init; }
    public ConflictPolicy Conflict { get; init; } = ConflictPolicy.LeaveFailed;
}

public sealed record JobSpec(Operation Operation, IReadOnlyList<string> Sources, string Destination, JobOptions Options);

public sealed class JobSource
{
    public required int Index { get; init; }
    public required string Path { get; init; }
    public RenameState Rename { get; set; }

    /// <summary>The name the source gets inside the destination folder.</summary>
    public string Leaf
    {
        get
        {
            string trimmed = Path.TrimEnd('\\');
            string name = System.IO.Path.GetFileName(trimmed);
            return name.Length > 0 ? name : trimmed.Replace(":", "").Replace("\\", "");
        }
    }
}

public sealed class JobRecord
{
    public required long Id { get; init; }
    public required Operation Operation { get; init; }
    public required string Destination { get; init; }
    public required JobOptions Options { get; set; }
    public required JobState State { get; set; }
    public bool ScanComplete { get; set; }
    public required DateTime CreatedUtc { get; init; }
    public DateTime? FinishedUtc { get; set; }
    public List<JobSource> Sources { get; } = [];

    public bool IsUnfinished => State is JobState.Active or JobState.Paused or JobState.PausedDiskFull;
}

/// <summary>One file or directory of a job. A worker owns it while processing it.</summary>
public sealed class ItemRecord
{
    public required long Id { get; init; }
    public required int SourceIndex { get; init; }

    /// <summary>Path relative to the source; empty for the source itself.</summary>
    public required string Rel { get; init; }
    public required bool IsDir { get; init; }

    /// <summary>Size and times of the source version being copied.</summary>
    public long Size { get; set; }
    public long LastWriteTicks { get; set; }
    public long CreationTicks { get; set; }
    public FileAttributes Attributes { get; set; }

    public ItemState State { get; set; }

    /// <summary>Bytes of the part file known to be on disk.</summary>
    public long Durable { get; set; }
    public int Attempts { get; set; }

    /// <summary>File name used at the destination when it differs from the source's.</summary>
    public string? TargetName { get; set; }
    public string? Error { get; set; }

    /// <summary>A warning about a finished item, such as the source changing during the copy.</summary>
    public string? Note { get; set; }

    public bool IsFinal => State is ItemState.Done or ItemState.Failed or ItemState.Skipped;
}

/// <summary>Notes the engine leaves on finished items. Stored in the journal and matched by the dashboard's
/// queries: add notes, do not reword these.</summary>
public static class ItemNotes
{
    public const string AlreadyThere = "Already at the destination.";
    public const string SourceChanged = "The source file changed while it was copied; the copy may not match its latest version.";
    public const string FolderKept = "The source folder was not removed because it still has files that were not moved.";
    public const string SkippedByUser = "Skipped by the user.";
}
