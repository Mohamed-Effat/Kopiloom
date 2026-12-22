using Kopiloom.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Kopiloom.App.Pages;

/// <summary>Starts a job from sources added with the pickers or dropped on the page.</summary>
public sealed partial class NewJobPage : Page
{
    static readonly int[] WorkerChoices = [1, 2, 4, 8, 16, 32, 64];

    readonly DashboardWindow window;

    internal NewJobPage(DashboardWindow window)
    {
        this.window = window;
        InitializeComponent();
        var settings = App.Settings;
        foreach (string folder in settings.RecentDestinations) DestinationBox.Items.Add(folder);
        WorkersBox.Items.Add(new ComboBoxItem { Content = "Automatic", Tag = 0 });
        foreach (int n in WorkerChoices) WorkersBox.Items.Add(new ComboBoxItem { Content = n.ToString(), Tag = n });
        WorkersBox.SelectedIndex = settings.DefaultWorkers is { } w && Array.IndexOf(WorkerChoices, w) is >= 0 and var i ? i + 1 : 0;
        VerifyBox.IsChecked = settings.VerifyByDefault;
        ConflictBox.SelectedItem = ConflictBox.Items.OfType<ComboBoxItem>().First(c => (string)c.Tag == settings.DefaultConflict.ToString());
        UpdateSources();
    }

    IEnumerable<string> Sources => SourceList.Items.OfType<string>();

    void AddSources(IEnumerable<string> paths)
    {
        foreach (string path in paths)
            if (!Sources.Contains(path, StringComparer.OrdinalIgnoreCase)) SourceList.Items.Add(path);
        UpdateSources();
    }

    void UpdateSources()
    {
        DropHint.Visibility = SourceList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RemoveSourceButton.IsEnabled = SourceList.SelectedItems.Count > 0;
    }

    void OnSourceSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSources();

    void OnRemoveSourceClick(object sender, RoutedEventArgs e)
    {
        foreach (var item in SourceList.SelectedItems.ToList()) SourceList.Items.Remove(item);
        UpdateSources();
    }

    async void OnAddFilesClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window.WindowHandle);
        var picked = await picker.PickMultipleFilesAsync();
        if (picked is not null) AddSources(picked.Select(f => f.Path));
    }

    async void OnAddFolderClick(object sender, RoutedEventArgs e)
    {
        var folder = await PickFolderAsync();
        if (folder is not null) AddSources([folder]);
    }

    async void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var folder = await PickFolderAsync();
        if (folder is not null) DestinationBox.Text = folder;
    }

    async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window.WindowHandle);
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Add";
    }

    async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        AddSources(items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)));
    }

    void OnStartClick(object sender, RoutedEventArgs e) => _ = StartAsync(afterOthers: false);

    void OnQueueClick(object sender, RoutedEventArgs e) => _ = StartAsync(afterOthers: true);

    async Task StartAsync(bool afterOthers)
    {
        HideError();
        var sources = Sources.ToList();
        string destination = (DestinationBox.Text ?? "").Trim().Trim('"');
        if (sources.Count == 0)
        {
            ShowError("Add at least one file or folder to copy or move.");
            return;
        }
        if (destination.Length == 0 || !Path.IsPathFullyQualified(destination))
        {
            ShowError("Choose a destination folder, such as D:\\Backup or \\\\server\\share\\folder.");
            return;
        }
        var operation = OperationButtons.SelectedIndex == 1 ? JobOperation.Move : JobOperation.Copy;
        int workers = WorkersBox.SelectedItem is ComboBoxItem { Tag: int w } ? w : 0;
        var conflict = ConflictBox.SelectedItem is ComboBoxItem { Tag: string tag } && Enum.TryParse<JobConflict>(tag, out var c) ? c : JobConflict.Ask;
        var request = new StartJobRequest(operation, sources, destination, workers > 0 ? workers : null, VerifyBox.IsChecked == true, conflict, afterOthers);

        StartButton.IsEnabled = QueueButton.IsEnabled = false;
        try
        {
            var started = await window.Agent.RequestAsync<StartJobResponse>(request);
            App.UpdateSettings(s => s.AddRecentDestination(destination));
            window.ShowJob(started.JobId);
        }
        catch (Exception ex) when (ex is AgentException or TimeoutException or IOException)
        {
            ShowError(ex.Message);
        }
        finally
        {
            StartButton.IsEnabled = QueueButton.IsEnabled = true;
        }
    }

    void ShowError(string message)
    {
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
        ErrorBar.Visibility = Visibility.Visible;
    }

    void HideError()
    {
        ErrorBar.IsOpen = false;
        ErrorBar.Visibility = Visibility.Collapsed;
    }

    void OnErrorClosed(InfoBar sender, InfoBarClosedEventArgs args) => sender.Visibility = Visibility.Collapsed;
}
