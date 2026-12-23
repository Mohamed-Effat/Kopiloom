using System.Text.Json.Serialization;

namespace Kopiloom.Protocol;

/// <remarks>The names travel as strings between the agent and its clients, which may be different
/// versions during an update: add values, do not rename them.</remarks>
public enum JobOperation { Copy, Move }

/// <remarks><see cref="Ask"/> waits for the user to choose for each file; <see cref="LeaveFailed"/> lists the file as
/// failed, to retry later.</remarks>
public enum JobConflict { Ask, Skip, Overwrite, OverwriteIfOlder, KeepBoth, LeaveFailed }

public enum JobStatus
{
    /// <summary>Waiting for a running job that uses the same disk or server.</summary>
    Queued,
    Running,
    Paused,
    PausedDiskFull,
    Done,
    DoneWithErrors,
    Cancelled,
    /// <summary>Unfinished and not running, such as before the agent resumes it.</summary>
    Interrupted,
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(StartJobRequest), "startJob")]
[JsonDerivedType(typeof(ListJobsRequest), "listJobs")]
[JsonDerivedType(typeof(GetErrorsRequest), "getErrors")]
[JsonDerivedType(typeof(PauseRequest), "pause")]
[JsonDerivedType(typeof(ResumeRequest), "resume")]
[JsonDerivedType(typeof(CancelRequest), "cancel")]
[JsonDerivedType(typeof(RetryRequest), "retry")]
[JsonDerivedType(typeof(WatchRequest), "watch")]
[JsonDerivedType(typeof(ShutdownRequest), "shutdown")]
[JsonDerivedType(typeof(GetJobDetailsRequest), "getJobDetails")]
[JsonDerivedType(typeof(ListItemsRequest), "listItems")]
[JsonDerivedType(typeof(SkipRequest), "skip")]
[JsonDerivedType(typeof(RemoveJobsRequest), "removeJobs")]
[JsonDerivedType(typeof(ReloadSettingsRequest), "reloadSettings")]
[JsonDerivedType(typeof(PickDestinationRequest), "pickDestination")]
[JsonDerivedType(typeof(ClipboardRequest), "clipboard")]
[JsonDerivedType(typeof(PasteRequest), "paste")]
[JsonDerivedType(typeof(ResolveConflictRequest), "resolveConflict")]
[JsonDerivedType(typeof(JobDetailsResponse), "jobDetails")]
[JsonDerivedType(typeof(ItemsResponse), "items")]
[JsonDerivedType(typeof(PickDestinationResponse), "pickDestinationReady")]
[JsonDerivedType(typeof(OkResponse), "ok")]
[JsonDerivedType(typeof(ErrorResponse), "error")]
[JsonDerivedType(typeof(StartJobResponse), "jobStarted")]
[JsonDerivedType(typeof(JobsResponse), "jobs")]
[JsonDerivedType(typeof(ErrorsResponse), "errors")]
[JsonDerivedType(typeof(SnapshotEvent), "snapshot")]
public abstract record Message
{
    /// <summary>Pairs a response with its request; events carry the id of the request that asked for them.</summary>
    public int Id { get; init; }
}

public abstract record Request : Message;

/// <param name="Workers">Null for the default in the settings, or the agent's choice by source.</param>
/// <param name="Verify">Null for the default in the settings.</param>
/// <param name="Conflict">Null for the default in the settings.</param>
/// <param name="AfterOthers">Runs after every job that is running or queued now, whatever disks they use.</param>
public sealed record StartJobRequest(
    JobOperation Operation, IReadOnlyList<string> Sources, string Destination,
    int? Workers = null, bool? Verify = null, JobConflict? Conflict = null, bool AfterOthers = false) : Request;

public sealed record ListJobsRequest : Request;

public sealed record GetErrorsRequest(long JobId) : Request;

/// <param name="JobId">One job, or every job when null.</param>
/// <param name="InterruptedOnly">With no job id, only the jobs that were interrupted and have not resumed yet.</param>
public sealed record PauseRequest(long? JobId, bool InterruptedOnly = false) : Request;

/// <inheritdoc cref="PauseRequest"/>
public sealed record ResumeRequest(long? JobId, bool InterruptedOnly = false) : Request;

public sealed record CancelRequest(long JobId) : Request;

/// <param name="ItemIds">Only these failed items; every failed item when null.</param>
public sealed record RetryRequest(long JobId, JobConflict? Conflict = null, IReadOnlyList<long>? ItemIds = null) : Request;

/// <summary>Marks failed items skipped, then runs the job again so it finishes, as a retry does.</summary>
/// <param name="ItemIds">Only these failed items; every failed item when null.</param>
public sealed record SkipRequest(long JobId, IReadOnlyList<long>? ItemIds = null) : Request;

public sealed record GetJobDetailsRequest(long JobId) : Request;

/// <param name="Search">Part of a file's path, matched without regard to case.</param>
public sealed record ListItemsRequest(long JobId, ItemFilter Filter, string? Search, int Offset, int Limit) : Request;

/// <summary>Deletes finished jobs from the journal; files are not touched.</summary>
public sealed record RemoveJobsRequest(IReadOnlyList<long> JobIds) : Request;

/// <summary>The settings file changed; the agent reads it again.</summary>
public sealed record ReloadSettingsRequest : Request;

/// <summary>An item from Explorer's "Copy to…" or "Move to…". Explorer starts one process per selected item;
/// the agent gathers the items that arrive close together.</summary>
/// <remarks>The first request of a group is answered with <see cref="PickDestinationResponse"/> once the group is
/// complete, and its sender opens the destination picker. The others are answered at once with <see cref="OkResponse"/>.</remarks>
public sealed record PickDestinationRequest(JobOperation Operation, string Path) : Request;

/// <summary>An item from Explorer's "Kopiloom: Copy" or "Kopiloom: Cut", kept for a later paste. Items that arrive
/// close together form one selection, which replaces the previous one.</summary>
public sealed record ClipboardRequest(JobOperation Operation, string Path) : Request;

/// <summary>The user's answer for a file whose name is already taken at the destination.</summary>
/// <param name="ItemId">The file asked about; with <paramref name="ForAll"/>, any of them.</param>
/// <param name="Choice">Skip, Overwrite or KeepBoth.</param>
/// <param name="ForAll">Applies to every file of the job that is waiting or will conflict later.</param>
public sealed record ResolveConflictRequest(long JobId, long? ItemId, JobConflict Choice, bool ForAll) : Request;

/// <summary>Starts a job with the items of the last copy or cut; a cut is then forgotten.</summary>
public sealed record PasteRequest(string Destination) : Request;

/// <summary>Asks for <see cref="SnapshotEvent"/>s four times a second, for one job or, with no id, every
/// job that is not finished or finished in the last minute.</summary>
public sealed record WatchRequest(long? JobId) : Request;

/// <summary>Stops every job and then the agent.</summary>
/// <param name="KeepJobsActive">Leaves running jobs marked as running, so the next start resumes them, as for an update.
/// Otherwise they are paused.</param>
public sealed record ShutdownRequest(bool KeepJobsActive = false) : Request;

public abstract record Response : Message;

public sealed record OkResponse : Response;

public sealed record ErrorResponse(string Message) : Response;

public sealed record StartJobResponse(long JobId, bool Continued) : Response;

public sealed record JobsResponse(IReadOnlyList<JobInfo> Jobs) : Response;

public sealed record ErrorsResponse(IReadOnlyList<FailedItem> Items) : Response;

public sealed record SnapshotEvent(IReadOnlyList<JobSnapshot> Jobs) : Message;

public sealed record JobDetailsResponse(JobDetails Details) : Response;

public sealed record ItemsResponse(IReadOnlyList<JobItem> Items, long Total) : Response;

public sealed record PickDestinationResponse(JobOperation Operation, IReadOnlyList<string> Paths) : Response;

public sealed record JobInfo(
    long Id, JobOperation Operation, IReadOnlyList<string> Sources, string Destination, JobStatus Status,
    DateTime CreatedUtc, DateTime? FinishedUtc)
{
    public long TotalFiles { get; init; }
    public long TotalBytes { get; init; }
    public long DoneFiles { get; init; }
    public long DoneBytes { get; init; }
    public long FailedItems { get; init; }
    public long SkippedFiles { get; init; }
}

public sealed record FailedItem(string Path, string Error);

/// <param name="Path">The source's name followed by the path inside it.</param>
/// <param name="Destination">The file already at the destination.</param>
public sealed record ConflictQuestion(long ItemId, string Path, string Destination, long SourceSize, DateTime SourceLastWriteUtc,
    long DestinationSize, DateTime DestinationLastWriteUtc);

public enum ItemFilter { All, Failed, Skipped, Changed, NotDone, Done }

public enum ItemStatus { Waiting, Copying, Done, Skipped, Failed }

/// <param name="Path">The source's name followed by the path inside it.</param>
public sealed record JobItem(long Id, string Path, bool IsDir, long Size, ItemStatus Status, string? Error, string? Note);

/// <param name="Name">The source's name, then the folder: <c>Repos\src</c>. For files directly in a source, the source's name alone.</param>
/// <param name="IsLooseFiles">The row stands for the files directly inside a source folder.</param>
public sealed record FolderProgress(string Name, bool IsLooseFiles, long TotalFiles, long TotalBytes, long DoneFiles, long DoneBytes, long FailedItems);

public sealed record JobDetails(
    JobInfo Info, int Workers, bool Verify, JobConflict Conflict, IReadOnlyList<FolderProgress> Folders, long ChangedFiles);

public sealed record JobSnapshot
{
    public required long Id { get; init; }
    public required JobOperation Operation { get; init; }
    public required IReadOnlyList<string> Sources { get; init; }
    public required string Destination { get; init; }
    public required JobStatus Status { get; init; }
    public long TotalFiles { get; init; }
    public long TotalBytes { get; init; }
    public long DoneFiles { get; init; }
    public long DoneBytes { get; init; }
    public long FailedItems { get; init; }
    public long SkippedFiles { get; init; }
    public bool ScanComplete { get; init; }
    public double BytesPerSecond { get; init; }

    /// <summary>The root that cannot be reached while the job waits for the network.</summary>
    public string? WaitingFor { get; init; }

    public IReadOnlyList<string> Current { get; init; } = [];

    public long? DiskFullNeeds { get; init; }

    /// <summary>Why the job stopped, when it stopped because of an error rather than finishing.</summary>
    public string? Error { get; init; }

    /// <summary>Files waiting for the user to choose what to do about a file of the same name at the destination.</summary>
    public int ConflictCount { get; init; }

    /// <summary>The first of those files.</summary>
    public ConflictQuestion? Conflict { get; init; }

    /// <summary>For a queued job, the job it waits for.</summary>
    public long? QueuedBehind { get; init; }

    /// <summary>The job was added to the queue to run after the jobs before it, whatever disks they use.</summary>
    public bool AfterOthers { get; init; }

    /// <summary>When the job last finished; a retry gives it a new one.</summary>
    public DateTime? FinishedUtc { get; init; }

    public bool IsFinished => Status is JobStatus.Done or JobStatus.DoneWithErrors or JobStatus.Cancelled;
}

[JsonSourceGenerationOptions(UseStringEnumConverter = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Message))]
public sealed partial class ProtocolJson : JsonSerializerContext;
