using Kopiloom.Protocol;

namespace Kopiloom.Core;

/// <summary>Converts between the engine's types and the protocol's.</summary>
public static class Snapshots
{
    public static JobSnapshot Create(JobRecord job, JobProgress? progress, JobStatus status, double bytesPerSecond, string? error = null) => new()
    {
        Id = job.Id,
        Operation = ToProtocol(job.Operation),
        Sources = [.. job.Sources.Select(s => s.Path)],
        Destination = job.Destination,
        Status = status,
        TotalFiles = progress?.TotalFiles ?? 0,
        TotalBytes = progress?.TotalBytes ?? 0,
        DoneFiles = progress?.DoneFiles ?? 0,
        DoneBytes = progress?.DoneBytes ?? 0,
        FailedItems = progress?.FailedItems ?? 0,
        SkippedFiles = progress?.SkippedFiles ?? 0,
        ScanComplete = progress?.ScanComplete ?? job.ScanComplete,
        BytesPerSecond = bytesPerSecond,
        WaitingFor = progress?.WaitingFor,
        Current = progress is null ? [] : [.. progress.Current],
        DiskFullNeeds = progress?.DiskFullNeeds,
        Error = error,
        FinishedUtc = status is JobStatus.Done or JobStatus.DoneWithErrors or JobStatus.Cancelled ? job.FinishedUtc : null,
        ConflictCount = progress?.ConflictCount ?? 0,
        Conflict = progress?.Conflicts.FirstOrDefault() is { } c
            ? new ConflictQuestion(c.ItemId, c.Path, c.Destination, c.SourceSize, new DateTime(c.SourceLastWriteTicks, DateTimeKind.Utc),
                c.DestinationSize, new DateTime(c.DestinationLastWriteTicks, DateTimeKind.Utc))
            : null,
    };

    public static JobInfo Info(JobRecord job, JobStatus status) => new(
        job.Id, ToProtocol(job.Operation), [.. job.Sources.Select(s => s.Path)], job.Destination, status, job.CreatedUtc, job.FinishedUtc);

    public static JobInfo Info(JobRecord job, JobStatus status, ItemTotals totals) => Info(job, status) with
    {
        TotalFiles = totals.TotalFiles,
        TotalBytes = totals.TotalBytes,
        DoneFiles = totals.DoneFiles,
        DoneBytes = totals.DoneBytes,
        FailedItems = totals.Failed,
        SkippedFiles = totals.Skipped,
    };

    public static ItemTotals Totals(JobProgress p) =>
        new(p.TotalFiles, p.TotalBytes, p.DoneFiles, p.DoneBytes, p.FailedItems, p.SkippedFiles, 0);

    public static JobDetails Details(JobRecord job, JobInfo info, JournalQueries queries) => new(
        info, job.Options.Workers, job.Options.Verify, ToProtocol(job.Options.Conflict),
        [.. queries.Folders(job.Id).Select(f =>
        {
            string leaf = job.Sources[f.SourceIndex].Leaf;
            bool loose = f.Folder == "*";
            return new FolderProgress(f.Folder.Length == 0 || loose ? leaf : leaf + "\\" + f.Folder, loose,
                f.Totals.TotalFiles, f.Totals.TotalBytes, f.Totals.DoneFiles, f.Totals.DoneBytes, f.Totals.Failed);
        })],
        queries.Totals(job.Id).Changed);

    public static JobItem ToProtocol(JobRecord job, ItemRecord i)
    {
        string leaf = job.Sources[i.SourceIndex].Leaf;
        var status = i.State switch
        {
            ItemState.Done => ItemStatus.Done,
            ItemState.Skipped => ItemStatus.Skipped,
            ItemState.Failed => ItemStatus.Failed,
            ItemState.Pending => ItemStatus.Waiting,
            _ => ItemStatus.Copying,
        };
        return new JobItem(i.Id, i.Rel.Length == 0 ? leaf : leaf + "\\" + i.Rel, i.IsDir, i.Size, status, i.Error, i.Note);
    }

    public static ItemQuery FromProtocol(ItemFilter filter) => filter switch
    {
        ItemFilter.Failed => ItemQuery.Failed,
        ItemFilter.Skipped => ItemQuery.Skipped,
        ItemFilter.Changed => ItemQuery.Changed,
        ItemFilter.NotDone => ItemQuery.NotDone,
        ItemFilter.Done => ItemQuery.Done,
        _ => ItemQuery.All,
    };

    public static JobConflict ToProtocol(ConflictPolicy conflict) => conflict switch
    {
        ConflictPolicy.Skip => JobConflict.Skip,
        ConflictPolicy.Overwrite => JobConflict.Overwrite,
        ConflictPolicy.OverwriteIfOlder => JobConflict.OverwriteIfOlder,
        ConflictPolicy.KeepBoth => JobConflict.KeepBoth,
        ConflictPolicy.Prompt => JobConflict.Ask,
        _ => JobConflict.LeaveFailed,
    };

    /// <summary>The status of a job that is not running.</summary>
    public static JobStatus StatusOf(JobState state) => state switch
    {
        JobState.Active => JobStatus.Interrupted,
        JobState.Paused => JobStatus.Paused,
        JobState.PausedDiskFull => JobStatus.PausedDiskFull,
        JobState.Done => JobStatus.Done,
        JobState.DoneWithErrors => JobStatus.DoneWithErrors,
        _ => JobStatus.Cancelled,
    };

    public static JobOperation ToProtocol(Operation operation) => operation == Operation.Move ? JobOperation.Move : JobOperation.Copy;

    public static Operation FromProtocol(JobOperation operation) => operation == JobOperation.Move ? Operation.Move : Operation.Copy;

    public static ConflictPolicy FromProtocol(JobConflict conflict) => conflict switch
    {
        JobConflict.Skip => ConflictPolicy.Skip,
        JobConflict.Overwrite => ConflictPolicy.Overwrite,
        JobConflict.OverwriteIfOlder => ConflictPolicy.OverwriteIfOlder,
        JobConflict.KeepBoth => ConflictPolicy.KeepBoth,
        JobConflict.LeaveFailed => ConflictPolicy.LeaveFailed,
        _ => ConflictPolicy.Prompt,
    };

    /// <summary>Counts read from the journal, for a job that is not running.</summary>
    public static JobProgress ProgressFromJournal(Journal journal, long jobId)
    {
        var progress = new JobProgress();
        foreach (var item in journal.LoadItems(jobId)) progress.Load(item);
        progress.ScanComplete = journal.GetJob(jobId)?.ScanComplete ?? false;
        return progress;
    }

    /// <summary>Failed items with their source-relative paths, for the error list.</summary>
    public static List<FailedItem> Errors(Journal journal, long jobId)
    {
        var job = journal.GetJob(jobId) ?? throw new ArgumentException($"There is no job {jobId}.", nameof(jobId));
        return [.. journal.LoadItems(jobId).Where(i => i.State == ItemState.Failed).Select(i =>
        {
            string leaf = job.Sources[i.SourceIndex].Leaf;
            return new FailedItem(i.Rel.Length == 0 ? leaf : leaf + "\\" + i.Rel, i.Error ?? "");
        })];
    }
}
