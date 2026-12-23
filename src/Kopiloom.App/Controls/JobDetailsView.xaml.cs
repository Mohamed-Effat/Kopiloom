using System.Collections.ObjectModel;
using System.Diagnostics;
using Kopiloom.App.Models;
using Kopiloom.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Kopiloom.App.Controls;

/// <summary>One job in full: live numbers, the folder table, the file list with filters, and failed-file actions.</summary>
public sealed partial class JobDetailsView : UserControl
{
    const int PageSize = 500;

    readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    readonly List<FileRow> files = [];
    readonly ObservableCollection<FolderRow> folders = [];
    DashboardWindow? window;
    JobRow? row;
    JobDetails? details;
    long fileTotal;
    bool filesLoaded, loadingFiles, reloadFiles;
    JobStatus? lastStatus;
    DateTime? lastFinished;
    long lastFailed;
    int generation;

    public JobDetailsView()
    {
        InitializeComponent();
        Label(PauseButton, "Pause");
        Label(CancelButton, "Cancel the job");
        Label(OpenButton, "Open the destination folder");
        Label(ReportButton, "Save a report as Markdown");
        Label(RemoveButton, "Remove from the list");
        FilterBox.SelectedIndex = 0;
        FolderList.ItemsSource = folders;
        Conflicts.Answered += (item, choice, all) =>
        {
            if (row is not null) _ = SendAsync(new ResolveConflictRequest(row.Id, item, choice, all), reloadAfter: false);
        };
        refreshTimer.Tick += (_, _) => _ = LoadDetailsAsync();
        searchTimer.Tick += (_, _) => { searchTimer.Stop(); _ = LoadFilesAsync(reset: true); };
    }

    /// <summary>Raised with the job's id after it was removed from the list.</summary>
    public event Action<long>? Removed;

    internal void Initialize(DashboardWindow owner) => window = owner;

    AgentConnection Agent => window!.Agent;

    internal void Show(JobRow job)
    {
        if (row == job) return;
        if (row is not null) row.Changed -= OnRowChanged;
        row = job;
        row.Changed += OnRowChanged;
        lastStatus = job.Status;
        lastFinished = job.FinishedUtc;
        lastFailed = job.FailedItems;
        generation++;
        details = null;
        files.Clear();
        filesLoaded = false;
        FileList.ItemsSource = null;
        folders.Clear();
        HideError();
        OnRowChanged(job);
        _ = LoadDetailsAsync();
        if (Tabs.SelectedItem == FilesTab) _ = LoadFilesAsync(reset: true);
        refreshTimer.Start();
    }

    public void Stop()
    {
        refreshTimer.Stop();
        searchTimer.Stop();
        if (row is not null) row.Changed -= OnRowChanged;
        row = null;
    }

    // ---- Live numbers ----

    void OnRowChanged(JobRow r)
    {
        if (r != row) return;
        bool move = r.Operation == JobOperation.Move;
        TitleText.Text = $"{(move ? "Move" : "Copy")} {(r.Sources.Count == 1 ? Format.Leaf(r.Sources[0]) : $"{r.Sources.Count:N0} items")} · job {r.Id}";
        PathsText.Text = $"{string.Join("; ", r.Sources)}  →  {r.Destination}";
        ToolTipService.SetToolTip(PathsText, $"{string.Join("\n", r.Sources)}\nto {r.Destination}");

        Bar.Value = r.Percent;
        Bar.IsIndeterminate = r.IsIndeterminate;
        Bar.ShowPaused = r.ShowPaused;
        Bar.ShowError = r.ShowError;
        StatusText.Text = r.Describe();
        Conflicts.Show(r.ConflictCount, r.Status == JobStatus.Running ? r.Conflict : null);

        string plus = r.ScanComplete ? "" : "+";
        FilesText.Text = $"Files: {r.DoneFiles:N0} of {r.TotalFiles:N0}{plus}";
        SizeText.Text = $"Size: {Format.Size(r.DoneBytes)} of {Format.Size(r.TotalBytes)}{plus}";
        SpeedText.Text = r.Status == JobStatus.Running && r.BytesPerSecond > 0 ? $"Speed: {Format.Size(r.BytesPerSecond)}/s" : "";
        CountsText.Text = $"Already there or skipped: {r.SkippedFiles:N0}   Failed: {r.FailedItems:N0}"
                          + (details is { ChangedFiles: > 0 } d ? $"   Changed during copy: {d.ChangedFiles:N0}" : "");
        TimesText.Text = $"Started {Format.When(r.CreatedUtc)}" + (r.FinishedUtc is { } f ? $" · finished {Format.When(f)} · took {Format.Duration(f - r.CreatedUtc)}" : "");

        bool canPause = !r.IsFinished;
        PauseButton.Visibility = canPause ? Visibility.Visible : Visibility.Collapsed;
        PauseIcon.Glyph = r.IsPaused ? "\uE768" : "\uE769";
        Label(PauseButton, r.IsPaused ? "Resume" : "Pause");
        CancelButton.Visibility = canPause ? Visibility.Visible : Visibility.Collapsed;
        RetryButton.Visibility = r.FailedItems > 0 && r.Status != JobStatus.Running ? Visibility.Visible : Visibility.Collapsed;
        RemoveButton.Visibility = r.IsFinished ? Visibility.Visible : Visibility.Collapsed;
        bool showSelectionActions = SelectedFilter == ItemFilter.Failed && r.Status != JobStatus.Running;
        RetrySelectedButton.Visibility = SkipSelectedButton.Visibility = showSelectionActions ? Visibility.Visible : Visibility.Collapsed;
        FileList.SelectionMode = showSelectionActions ? ListViewSelectionMode.Extended : ListViewSelectionMode.None;
        UpdateSelectionButtons();

        Graph.Visibility = r.Speeds.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        Graph.Show(r.Speeds);
        // Folder totals move only while files are being copied: not for a queued or paused job, nor while the job
        // waits for the network.
        bool moving = r.Status == JobStatus.Running && r.WaitingFor is null;
        if (moving && !refreshTimer.IsEnabled) refreshTimer.Start();
        else if (!moving) refreshTimer.Stop();

        // A retry can start and finish between two snapshots, leaving only a new finish time behind.
        bool statusChanged = r.Status != lastStatus || r.FinishedUtc != lastFinished, failedChanged = r.FailedItems != lastFailed;
        lastStatus = r.Status;
        lastFinished = r.FinishedUtc;
        lastFailed = r.FailedItems;
        if (statusChanged)
        {
            _ = LoadDetailsAsync();
            FilesOutOfDate();
        }
        else if (failedChanged && SelectedFilter == ItemFilter.Failed) FilesOutOfDate();
    }

    /// <summary>Reloads the file list now if it is showing, or the next time it is shown.</summary>
    void FilesOutOfDate()
    {
        if (!filesLoaded) return;
        if (Tabs.SelectedItem == FilesTab) _ = LoadFilesAsync(reset: true);
        else filesLoaded = false;
    }

    async Task LoadDetailsAsync()
    {
        if (row is null) return;
        var job = row;
        int mine = generation;
        try
        {
            var loaded = (await Agent.RequestAsync<JobDetailsResponse>(new GetJobDetailsRequest(job.Id))).Details;
            if (mine != generation) return;
            details = loaded;
            // A running job's numbers come from the live snapshots; the others take the journal's, such as a new
            // finish time after a retry.
            if (loaded.Info.Status != JobStatus.Running) job.Update(loaded.Info);
            OptionsText.Text = $"Options: {Format.Count(loaded.Workers, "file", "files")} at once · {(loaded.Verify ? "copies compared with the originals" : "copies not compared")} · a different file with the same name: {Choices.Describe(loaded.Conflict)}";
            UpdateFolders(loaded.Folders);
            if (Tabs.SelectedItem == FoldersTab) ShowListState(loaded.Folders.Count, loaded.Folders.Count, "No files yet.");
            OnRowChanged(job);
        }
        catch (Exception e) when (e is AgentException or TimeoutException or IOException)
        {
            refreshTimer.Stop();
        }
    }

    /// <summary>Changes the rows in place, adding and removing only what differs.</summary>
    void UpdateFolders(IReadOnlyList<FolderProgress> latest)
    {
        var byName = folders.ToDictionary(f => f.Name);
        var wanted = latest.Select(f => (Row: byName.TryGetValue(f.IsLooseFiles ? $"Files in {f.Name}" : f.Name, out var r) ? r : null, Progress: f)).ToList();
        for (int i = folders.Count - 1; i >= 0; i--)
            if (!wanted.Any(w => w.Row == folders[i])) folders.RemoveAt(i);
        for (int i = 0; i < wanted.Count; i++)
        {
            var (existing, progress) = wanted[i];
            if (existing is not null)
            {
                existing.Update(progress);
                int at = folders.IndexOf(existing);
                if (at != i) folders.Move(at, i);
            }
            else folders.Insert(i, new FolderRow(progress));
        }
    }

    // ---- Folders and files ----

    ItemFilter SelectedFilter =>
        FilterBox.SelectedItem is ComboBoxItem { Tag: string tag } && Enum.TryParse<ItemFilter>(tag, out var f) ? f : ItemFilter.All;

    void OnTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        bool showFiles = sender.SelectedItem == FilesTab;
        FolderList.Visibility = showFiles ? Visibility.Collapsed : Visibility.Visible;
        FileList.Visibility = FilesToolbar.Visibility = showFiles ? Visibility.Visible : Visibility.Collapsed;
        if (showFiles)
        {
            if (!filesLoaded) _ = LoadFilesAsync(reset: true);
            else ShowListState(files.Count, fileTotal, EmptyFilesText());
        }
        else
        {
            MoreButton.Visibility = Visibility.Collapsed;
            int count = details?.Folders.Count ?? 0;
            ShowListState(count, count, "No files yet.");
        }
    }

    /// <summary>Opens the file list showing only failed files.</summary>
    public void ShowFailed()
    {
        FilterBox.SelectedIndex = 1;
        Tabs.SelectedItem = FilesTab;
    }

    void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (row is null) return;
        OnRowChanged(row);
        _ = LoadFilesAsync(reset: true);
    }

    void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        searchTimer.Stop();
        searchTimer.Start();
    }

    void OnRefreshFilesClick(object sender, RoutedEventArgs e) => _ = LoadFilesAsync(reset: true);

    void OnMoreClick(object sender, RoutedEventArgs e) => _ = LoadFilesAsync(reset: false);

    async Task LoadFilesAsync(bool reset)
    {
        if (row is null) return;
        if (loadingFiles)
        {
            // The page on its way back may predate what made this reload necessary, such as a retry finishing.
            reloadFiles |= reset;
            return;
        }
        loadingFiles = true;
        int mine = generation;
        try
        {
            var page = await Agent.RequestAsync<ItemsResponse>(
                new ListItemsRequest(row.Id, SelectedFilter, SearchBox.Text, reset ? 0 : files.Count, PageSize));
            if (mine != generation) return;
            if (reset) files.Clear();
            files.AddRange(page.Items.Select(i => new FileRow(i)));
            fileTotal = page.Total;
            filesLoaded = true;
            FileList.ItemsSource = null;
            FileList.ItemsSource = files;
            if (Tabs.SelectedItem == FilesTab) ShowListState(files.Count, fileTotal, EmptyFilesText());
        }
        catch (Exception e) when (e is AgentException or TimeoutException or IOException)
        {
            ShowError(e.Message);
        }
        finally
        {
            loadingFiles = false;
            if (reloadFiles)
            {
                reloadFiles = false;
                _ = LoadFilesAsync(reset: true);
            }
        }
    }

    string EmptyFilesText() => SelectedFilter switch
    {
        ItemFilter.Failed => "No failed files.",
        ItemFilter.Skipped => "No skipped files.",
        ItemFilter.Changed => "No file changed while it was copied.",
        ItemFilter.NotDone => "Every file is done.",
        _ => "No files match.",
    };

    void ShowListState(int shown, long total, string emptyText)
    {
        ListEmptyText.Text = emptyText;
        ListEmptyText.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool filesTab = Tabs.SelectedItem == FilesTab;
        ListCountText.Text = shown == 0 ? "" : filesTab ? $"Showing {shown:N0} of {total:N0}" : Format.Count(total, "folder", "folders");
        MoreButton.Visibility = filesTab && shown < total ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnFileSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectionButtons();

    void UpdateSelectionButtons()
    {
        bool any = FileList.SelectionMode != ListViewSelectionMode.None && FileList.SelectedItems.Count > 0;
        RetrySelectedButton.IsEnabled = SkipSelectedButton.IsEnabled = any;
    }

    List<long> SelectedIds() => [.. FileList.SelectedItems.OfType<FileRow>().Select(f => f.Item.Id)];

    // ---- Actions ----

    async Task SendAsync(Request request, bool reloadAfter = true)
    {
        if (row is null) return;
        HideError();
        try
        {
            await Agent.RequestAsync<OkResponse>(request);
            if (!reloadAfter) return;
            refreshTimer.Start();
            await LoadDetailsAsync();
            if (filesLoaded) await LoadFilesAsync(reset: true);
        }
        catch (Exception e) when (e is AgentException or TimeoutException or IOException)
        {
            ShowError(e.Message);
        }
    }

    void OnPauseClick(object sender, RoutedEventArgs e)
    {
        if (row is null) return;
        _ = SendAsync(row.IsPaused ? new ResumeRequest(row.Id) : new PauseRequest(row.Id));
    }

    async void OnCancelClick(object sender, RoutedEventArgs e)
    {
        if (row is null) return;
        bool move = row.Operation == JobOperation.Move;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Cancel this job?",
            Content = move ? "Files already moved stay at the destination; the rest stay where they are."
                           : "Files already copied stay at the destination.",
            PrimaryButtonText = "Cancel job",
            CloseButtonText = "Keep going",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await SendAsync(new CancelRequest(row.Id));
    }

    void OnRetryAllClick(object sender, RoutedEventArgs e)
    {
        if (row is null) return;
        JobConflict? conflict = ((MenuFlyoutItem)sender).Tag is string { Length: > 0 } tag && Enum.TryParse<JobConflict>(tag, out var c) ? c : null;
        _ = SendAsync(new RetryRequest(row.Id, conflict));
    }

    void OnSkipAllClick(object sender, RoutedEventArgs e)
    {
        if (row is not null) _ = SendAsync(new SkipRequest(row.Id));
    }

    void OnRetrySelectedClick(object sender, RoutedEventArgs e)
    {
        if (row is not null && SelectedIds() is { Count: > 0 } ids) _ = SendAsync(new RetryRequest(row.Id, null, ids));
    }

    void OnSkipSelectedClick(object sender, RoutedEventArgs e)
    {
        if (row is not null && SelectedIds() is { Count: > 0 } ids) _ = SendAsync(new SkipRequest(row.Id, ids));
    }

    void OnOpenClick(object sender, RoutedEventArgs e)
    {
        if (row is null) return;
        if (!Directory.Exists(row.Destination))
        {
            ShowError($"{row.Destination} does not exist.");
            return;
        }
        using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{row.Destination}\"") { UseShellExecute = true });
    }

    async void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (row is null) return;
        long id = row.Id;
        if (!await Dialogs.ConfirmRemoveAsync(XamlRoot, 1)) return;
        try
        {
            await Agent.RequestAsync<OkResponse>(new RemoveJobsRequest([id]));
            Stop();
            Removed?.Invoke(id);
        }
        catch (Exception ex) when (ex is AgentException or TimeoutException or IOException)
        {
            ShowError(ex.Message);
        }
    }

    async void OnReportClick(object sender, RoutedEventArgs e)
    {
        if (row is null || window is null) return;
        var job = row;
        var picker = new FileSavePicker { SuggestedFileName = $"Kopiloom job {job.Id}" };
        picker.FileTypeChoices.Add("Markdown", [".md"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window.WindowHandle);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        try
        {
            var loaded = details ?? (await Agent.RequestAsync<JobDetailsResponse>(new GetJobDetailsRequest(job.Id))).Details;
            var failed = (await Agent.RequestAsync<ErrorsResponse>(new GetErrorsRequest(job.Id))).Items;
            await File.WriteAllTextAsync(file.Path, Report.Build(job, loaded, failed));
        }
        catch (Exception ex) when (ex is AgentException or TimeoutException or IOException or UnauthorizedAccessException)
        {
            ShowError(ex.Message);
        }
    }

    void ShowError(string message)
    {
        ActionBar.Message = message;
        ActionBar.IsOpen = true;
        ActionBar.Visibility = Visibility.Visible;
    }

    void HideError()
    {
        ActionBar.IsOpen = false;
        ActionBar.Visibility = Visibility.Collapsed;
    }

    void OnActionBarClosed(InfoBar sender, InfoBarClosedEventArgs args) => sender.Visibility = Visibility.Collapsed;

    static void Label(Control control, string text)
    {
        ToolTipService.SetToolTip(control, text);
        AutomationProperties.SetName(control, text);
    }
}
