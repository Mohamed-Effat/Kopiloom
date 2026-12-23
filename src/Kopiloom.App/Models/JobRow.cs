using System.ComponentModel;
using System.Runtime.CompilerServices;
using Kopiloom.Protocol;

namespace Kopiloom.App.Models;

/// <summary>One job in the dashboard's list, updated from the job list and from live snapshots.</summary>
public sealed class JobRow : INotifyPropertyChanged
{
    const int SpeedSamples = 300;

    readonly Queue<double> speeds = new();
    DateTime lastSpeedSample = DateTime.MinValue;

    public JobRow(long id) => Id = id;

    public long Id { get; }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised when the job's numbers change, for the details view.</summary>
    public event Action<JobRow>? Changed;

    internal JobOperation Operation { get; private set; }
    internal IReadOnlyList<string> Sources { get; private set; } = [];
    internal string Destination { get; private set; } = "";
    internal JobStatus Status { get; private set; }
    internal DateTime CreatedUtc { get; private set; }
    internal DateTime? FinishedUtc { get; private set; }
    internal long TotalFiles { get; private set; }
    internal long TotalBytes { get; private set; }
    internal long DoneFiles { get; private set; }
    internal long DoneBytes { get; private set; }
    internal long FailedItems { get; private set; }
    internal long SkippedFiles { get; private set; }
    internal bool ScanComplete { get; private set; } = true;
    internal double BytesPerSecond { get; private set; }
    internal string? WaitingFor { get; private set; }
    internal long? QueuedBehind { get; private set; }
    internal bool AfterOthers { get; private set; }
    internal long? DiskFullNeeds { get; private set; }
    internal string? Error { get; private set; }
    internal IReadOnlyList<string> Current { get; private set; } = [];
    internal int ConflictCount { get; private set; }
    internal ConflictQuestion? Conflict { get; private set; }
    internal IReadOnlyCollection<double> Speeds => speeds;

    internal bool IsFinished => Status is JobStatus.Done or JobStatus.DoneWithErrors or JobStatus.Cancelled;
    internal bool IsActive => Status is JobStatus.Running or JobStatus.Queued;
    internal bool IsPaused => Status is JobStatus.Paused or JobStatus.PausedDiskFull or JobStatus.Interrupted;

    public string Title { get; private set; } = "";
    public string Subtitle { get; private set; } = "";
    public string StatusText { get; private set; } = "";
    public string Glyph { get; private set; } = "";
    public double Percent { get; private set; }
    public bool IsIndeterminate { get; private set; }
    public bool ShowPaused { get; private set; }
    public bool ShowError { get; private set; }

    internal void Update(JobInfo info)
    {
        Operation = info.Operation;
        Sources = info.Sources;
        Destination = info.Destination;
        Status = info.Status;
        CreatedUtc = info.CreatedUtc;
        FinishedUtc = info.FinishedUtc;
        TotalFiles = info.TotalFiles;
        TotalBytes = info.TotalBytes;
        DoneFiles = info.DoneFiles;
        DoneBytes = info.DoneBytes;
        FailedItems = info.FailedItems;
        SkippedFiles = info.SkippedFiles;
        if (Status != JobStatus.Running) BytesPerSecond = 0;
        Refresh();
    }

    internal void Update(JobSnapshot s)
    {
        Operation = s.Operation;
        Sources = s.Sources;
        Destination = s.Destination;
        Status = s.Status;
        TotalFiles = s.TotalFiles;
        TotalBytes = s.TotalBytes;
        DoneFiles = s.DoneFiles;
        DoneBytes = s.DoneBytes;
        FailedItems = s.FailedItems;
        SkippedFiles = s.SkippedFiles;
        ScanComplete = s.ScanComplete;
        BytesPerSecond = s.BytesPerSecond;
        WaitingFor = s.WaitingFor;
        QueuedBehind = s.QueuedBehind;
        AfterOthers = s.AfterOthers;
        DiskFullNeeds = s.DiskFullNeeds;
        Error = s.Error;
        Current = s.Current;
        ConflictCount = s.ConflictCount;
        Conflict = s.Conflict;
        FinishedUtc = s.IsFinished ? s.FinishedUtc ?? FinishedUtc ?? DateTime.UtcNow : null;
        if (s.Status == JobStatus.Running && DateTime.UtcNow - lastSpeedSample >= TimeSpan.FromSeconds(1))
        {
            lastSpeedSample = DateTime.UtcNow;
            speeds.Enqueue(s.BytesPerSecond);
            while (speeds.Count > SpeedSamples) speeds.Dequeue();
        }
        Refresh();
    }

    internal double Fraction => TotalBytes > 0 ? Math.Clamp((double)DoneBytes / TotalBytes, 0, 1) : IsFinished ? 1 : 0;

    internal bool Counting => !ScanComplete && !IsFinished;

    void Refresh()
    {
        bool move = Operation == JobOperation.Move;
        string items = Sources.Count == 1 ? Format.Leaf(Sources[0]) : $"{Sources.Count:N0} items";
        Set(nameof(Title), Title, $"{(move ? "Move" : "Copy")} {items}", v => Title = v);
        Set(nameof(Subtitle), Subtitle, $"to {Destination}", v => Subtitle = v);
        Set(nameof(Glyph), Glyph, move ? "\uE8DE" : "\uE8C8", v => Glyph = v);
        Set(nameof(StatusText), StatusText, Describe(), v => StatusText = v);
        Set(nameof(Percent), Percent, Fraction * 100, v => Percent = v);
        Set(nameof(IsIndeterminate), IsIndeterminate, Counting && Status == JobStatus.Running && WaitingFor is null, v => IsIndeterminate = v);
        Set(nameof(ShowPaused), ShowPaused, IsPaused || Status == JobStatus.Queued || WaitingFor is not null || ConflictCount > 0, v => ShowPaused = v);
        Set(nameof(ShowError), ShowError, Status is JobStatus.PausedDiskFull or JobStatus.DoneWithErrors || Error is not null, v => ShowError = v);
        Changed?.Invoke(this);
    }

    /// <summary>One line about where the job is.</summary>
    internal string Describe()
    {
        if (Error is not null) return $"Stopped: {Error}";
        return Status switch
        {
            JobStatus.Done => $"Done · {Format.Count(DoneFiles, "file", "files")} · {Format.Size(DoneBytes)}{When()}",
            JobStatus.DoneWithErrors => $"Done with {Format.Count(FailedItems, "error", "errors")}{When()}",
            JobStatus.Cancelled => $"Cancelled{When()}",
            JobStatus.Paused when !ScanComplete => $"Paused while counting files · {Format.Count(TotalFiles, "file", "files")} found so far",
            JobStatus.Paused => $"Paused at {Fraction * 100:0}%",
            JobStatus.PausedDiskFull => $"Paused: the destination disk is full. About {Format.Size(DiskFullNeeds ?? 0)} more is needed.",
            JobStatus.Queued when QueuedBehind is { } other => AfterOthers ? $"Waits for the jobs ahead (job {other})" : $"Waits for job {other} (same disk)",
            JobStatus.Queued => "Queued",
            JobStatus.Interrupted => "Interrupted; it resumes when the agent restarts it",
            _ when WaitingFor is { } root => $"Waiting for {root}…",
            _ when ConflictCount > 0 => $"Waiting for you: {Format.Count(ConflictCount, "file is", "files are")} already there",
            _ when Counting => $"Counting files… {Format.Count(DoneFiles, "file", "files")} done",
            _ when BytesPerSecond > 0 => $"{Fraction * 100:0}% · {Format.Size(BytesPerSecond)}/s · {Format.Duration(TimeSpan.FromSeconds((TotalBytes - DoneBytes) / BytesPerSecond))} left",
            _ => $"{Fraction * 100:0}%",
        };
    }

    /// <summary>What screen readers announce for the row.</summary>
    public override string ToString() => $"{Title} {Subtitle}. {StatusText}";

    string When() => FinishedUtc is { } at ? $" · {Format.When(at)}" : "";

    void Set<T>(string name, T old, T value, Action<T> assign)
    {
        if (EqualityComparer<T>.Default.Equals(old, value)) return;
        assign(value);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
