using Kopiloom.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Kopiloom.App.Controls;

/// <summary>One job: title, progress bar, speed and time left, and a details panel with a speed graph.</summary>
public sealed partial class JobCard : UserControl
{
    const int GraphSeconds = 60;

    readonly Queue<double> speeds = new();
    DateTime lastSample = DateTime.MinValue;

    public JobCard(long jobId)
    {
        JobId = jobId;
        InitializeComponent();
        Conflicts.Answered += (item, choice, all) => ConflictAnswered?.Invoke(this, item, choice, all);
    }

    /// <summary>The user answered about a file in the way: the file, the answer, and whether it holds for all of them.</summary>
    public event Action<JobCard, long, JobConflict, bool>? ConflictAnswered;

    public long JobId { get; }

    internal JobSnapshot? Last { get; private set; }

    public bool IsFinished => Last?.IsFinished == true;

    public bool HasErrors => Last is { Status: JobStatus.DoneWithErrors } or { Error: not null };

    public event Action<JobCard>? PauseClicked, ResumeClicked, CancelClicked, RetryClicked, Dismissed, SizeMayHaveChanged, DashboardClicked;

    internal void Update(JobSnapshot s)
    {
        Last = s;
        bool move = s.Operation == JobOperation.Move;
        string items = s.Sources.Count == 1 ? Format.Leaf(s.Sources[0]) : $"{s.Sources.Count:N0} items";
        string verb = s.IsFinished ? (move ? "Moved" : "Copied") : s.Status == JobStatus.Running ? (move ? "Moving" : "Copying") : (move ? "Move" : "Copy");
        TitleText.Text = $"{verb} {items} to {Format.Leaf(s.Destination)}";
        ToolTipService.SetToolTip(TitleText, $"{string.Join("\n", s.Sources)}\nto {s.Destination}");

        double fraction = s.TotalBytes > 0 ? Math.Clamp((double)s.DoneBytes / s.TotalBytes, 0, 1) : s.IsFinished ? 1 : 0;
        bool counting = !s.ScanComplete && !s.IsFinished;
        Bar.IsIndeterminate = counting && s.Status == JobStatus.Running && s.WaitingFor is null;
        Bar.Value = fraction * 100;
        Bar.ShowPaused = s.Status is JobStatus.Paused or JobStatus.Queued or JobStatus.Interrupted || s.WaitingFor is not null || s.ConflictCount > 0;
        Bar.ShowError = s.Status is JobStatus.PausedDiskFull or JobStatus.DoneWithErrors || s.Error is not null;
        PercentText.Text = counting || s.IsFinished ? "" : $"{fraction * 100:0}%";
        StatusText.Text = Status(s, counting, move);
        bool hadConflict = Conflicts.Visibility == Visibility.Visible;
        Conflicts.Show(s.ConflictCount, s.Status == JobStatus.Running ? s.Conflict : null);
        if (hadConflict != (Conflicts.Visibility == Visibility.Visible)) SizeMayHaveChanged?.Invoke(this);

        bool paused = s.Status is JobStatus.Paused or JobStatus.PausedDiskFull or JobStatus.Interrupted;
        PauseButton.Visibility = s.IsFinished ? Visibility.Collapsed : Visibility.Visible;
        PauseIcon.Glyph = paused ? "" : "";
        Label(PauseButton, paused ? "Resume" : "Pause");
        RetryButton.Visibility = s.Status == JobStatus.DoneWithErrors ? Visibility.Visible : Visibility.Collapsed;
        Label(CloseButton, s.IsFinished ? "Dismiss" : "Cancel");

        FilesText.Text = $"Files: {s.DoneFiles:N0} of {s.TotalFiles:N0}{(s.ScanComplete ? "" : "+")}";
        SizeText.Text = $"Size: {Format.Size(s.DoneBytes)} of {Format.Size(s.TotalBytes)}{(s.ScanComplete ? "" : "+")}";
        CountsText.Text = $"Already there: {s.SkippedFiles:N0}   Failed: {s.FailedItems:N0}";
        CurrentText.Text = s.Current.Count == 0 ? "" : string.Join("\n", s.Current.Take(3));
        CurrentText.Visibility = s.Current.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        if (DateTime.UtcNow - lastSample >= TimeSpan.FromSeconds(1) && s.Status == JobStatus.Running)
        {
            lastSample = DateTime.UtcNow;
            speeds.Enqueue(s.BytesPerSecond);
            while (speeds.Count > GraphSeconds) speeds.Dequeue();
            DrawGraph();
        }
    }

    static string Status(JobSnapshot s, bool counting, bool move)
    {
        if (s.Error is not null) return $"Stopped: {s.Error}";
        return s.Status switch
        {
            JobStatus.Done => $"Done · {Format.Count(s.DoneFiles, "file", "files")} · {Format.Size(s.DoneBytes)}",
            JobStatus.DoneWithErrors => $"Done with {Format.Count(s.FailedItems, "error", "errors")}",
            JobStatus.Cancelled => move ? "Cancelled. Files already moved stay at the destination." : "Cancelled. Files already copied stay at the destination.",
            JobStatus.Paused when !s.ScanComplete => $"Paused while counting files · {Format.Count(s.TotalFiles, "file", "files")} found so far",
            JobStatus.Paused => "Paused",
            JobStatus.PausedDiskFull => $"Paused: the destination disk is full. About {Format.Size(s.DiskFullNeeds ?? 0)} more is needed.",
            JobStatus.Queued => "Waiting for the job ahead on the same disk",
            JobStatus.Interrupted => "Interrupted; it resumes shortly",
            _ when s.WaitingFor is { } root => $"Waiting for {root}…",
            _ when s.ConflictCount > 0 => $"Waiting for you: {Format.Count(s.ConflictCount, "file is", "files are")} already there",
            _ when counting => $"Counting files… {Format.Count(s.DoneFiles, "file", "files")} done",
            _ when s.BytesPerSecond > 0 => $"{Format.Size(s.BytesPerSecond)}/s · {Format.Duration(TimeSpan.FromSeconds((s.TotalBytes - s.DoneBytes) / s.BytesPerSecond))} left",
            _ => "Starting…",
        };
    }

    void DrawGraph()
    {
        double width = Graph.ActualWidth, height = Graph.ActualHeight;
        SpeedLine.Points.Clear();
        if (width <= 0 || height <= 0 || speeds.Count < 2) return;
        double peak = Math.Max(speeds.Max(), 1);
        double step = width / (GraphSeconds - 1);
        double x = width - step * (speeds.Count - 1);
        foreach (double v in speeds)
        {
            SpeedLine.Points.Add(new Windows.Foundation.Point(x, height - 2 - v / peak * (height - 6)));
            x += step;
        }
        PeakText.Text = $"{Format.Size(peak)}/s";
    }

    /// <summary>Sets an icon button's tooltip and the name screen readers announce.</summary>
    static void Label(Button button, string text)
    {
        ToolTipService.SetToolTip(button, text);
        AutomationProperties.SetName(button, text);
    }

    void OnGraphSizeChanged(object sender, SizeChangedEventArgs e) => DrawGraph();

    void OnPauseClick(object sender, RoutedEventArgs e)
    {
        if (Last?.Status is JobStatus.Paused or JobStatus.PausedDiskFull or JobStatus.Interrupted) ResumeClicked?.Invoke(this);
        else PauseClicked?.Invoke(this);
    }

    void OnRetryClick(object sender, RoutedEventArgs e) => RetryClicked?.Invoke(this);

    void OnDashboardClick(object sender, RoutedEventArgs e) => DashboardClicked?.Invoke(this);

    void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (IsFinished) Dismissed?.Invoke(this);
        else CancelClicked?.Invoke(this);
    }

    void OnExpandClick(object sender, RoutedEventArgs e)
    {
        bool expand = Details.Visibility == Visibility.Collapsed;
        Details.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        ExpandIcon.Glyph = expand ? "" : "";
        Label(ExpandButton, expand ? "Hide details" : "Details");
        SizeMayHaveChanged?.Invoke(this);
        if (expand) DrawGraph();
    }
}
