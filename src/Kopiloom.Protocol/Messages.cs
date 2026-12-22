using System.Text.Json.Serialization;

namespace Kopiloom.Protocol;

/// <remarks>The names travel as strings between the agent and its clients, which may be different
/// versions during an update: add values, do not rename them.</remarks>
public enum JobOperation { Copy, Move }

public enum JobConflict { Ask, Skip, Overwrite, OverwriteIfOlder, KeepBoth }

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

public sealed record StartJobRequest(
    JobOperation Operation, IReadOnlyList<string> Sources, string Destination,
    int? Workers = null, bool Verify = false, JobConflict Conflict = JobConflict.Ask) : Request;

public sealed record ListJobsRequest : Request;

public sealed record GetErrorsRequest(long JobId) : Request;

/// <param name="JobId">One job, or every job when null.</param>
/// <param name="InterruptedOnly">With no job id, only the jobs that were interrupted and have not resumed yet.</param>
public sealed record PauseRequest(long? JobId, bool InterruptedOnly = false) : Request;

/// <inheritdoc cref="PauseRequest"/>
public sealed record ResumeRequest(long? JobId, bool InterruptedOnly = false) : Request;

public sealed record CancelRequest(long JobId) : Request;

public sealed record RetryRequest(long JobId, JobConflict? Conflict = null) : Request;

/// <summary>Asks for <see cref="SnapshotEvent"/>s four times a second, for one job or, with no id, every
/// job that is not finished or finished in the last minute.</summary>
public sealed record WatchRequest(long? JobId) : Request;

/// <summary>Pauses every job and stops the agent.</summary>
public sealed record ShutdownRequest : Request;

public abstract record Response : Message;

public sealed record OkResponse : Response;

public sealed record ErrorResponse(string Message) : Response;

public sealed record StartJobResponse(long JobId, bool Continued) : Response;

public sealed record JobsResponse(IReadOnlyList<JobInfo> Jobs) : Response;

public sealed record ErrorsResponse(IReadOnlyList<FailedItem> Items) : Response;

public sealed record SnapshotEvent(IReadOnlyList<JobSnapshot> Jobs) : Message;

public sealed record JobInfo(
    long Id, JobOperation Operation, IReadOnlyList<string> Sources, string Destination, JobStatus Status,
    DateTime CreatedUtc, DateTime? FinishedUtc);

public sealed record FailedItem(string Path, string Error);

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

    public bool IsFinished => Status is JobStatus.Done or JobStatus.DoneWithErrors or JobStatus.Cancelled;
}

[JsonSourceGenerationOptions(UseStringEnumConverter = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Message))]
public sealed partial class ProtocolJson : JsonSerializerContext;
