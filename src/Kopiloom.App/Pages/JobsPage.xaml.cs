using System.Collections.ObjectModel;
using Kopiloom.App.Models;
using Kopiloom.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kopiloom.App.Pages;

/// <summary>Every job, grouped into running and queued, paused, and history, with the selected job's details.</summary>
public sealed partial class JobsPage : Page
{
    readonly DashboardWindow window;
    readonly Dictionary<long, JobRow> rows = [];
    readonly ObservableCollection<JobRow> active = [], paused = [], history = [];
    readonly DispatcherTimer reloadTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    long? selectedId;
    bool changingSelection, loading;

    internal JobsPage(DashboardWindow window, long? select)
    {
        this.window = window;
        selectedId = select;
        InitializeComponent();
        ActiveList.ItemsSource = active;
        PausedList.ItemsSource = paused;
        HistoryList.ItemsSource = history;
        Details.Initialize(window);
        Details.Removed += id => { rows.Remove(id); Place(); ShowSelection(null); };

        reloadTimer.Tick += (_, _) => { reloadTimer.Stop(); _ = ReloadAsync(); };
        window.Agent.Snapshots += OnSnapshots;
        Unloaded += (_, _) =>
        {
            window.Agent.Snapshots -= OnSnapshots;
            reloadTimer.Stop();
            Details.Stop();
        };
        Loaded += (_, _) => _ = ReloadAsync();
        Place();
    }

    public void Select(long jobId)
    {
        selectedId = jobId;
        if (rows.ContainsKey(jobId)) ShowSelection(jobId);
        else _ = ReloadAsync();
    }

    async Task ReloadAsync()
    {
        if (loading) return;
        loading = true;
        try
        {
            var jobs = (await window.Agent.RequestAsync<JobsResponse>(new ListJobsRequest())).Jobs;
            var seen = new HashSet<long>();
            foreach (var info in jobs)
            {
                seen.Add(info.Id);
                if (!rows.TryGetValue(info.Id, out var row)) rows[info.Id] = row = new JobRow(info.Id);
                // A running job's live numbers come from the snapshots.
                if (info.Status != JobStatus.Running || row.Title.Length == 0) row.Update(info);
            }
            foreach (long gone in rows.Keys.Where(id => !seen.Contains(id)).ToList()) rows.Remove(gone);
            Place();
            if (selectedId is { } id && rows.ContainsKey(id)) ShowSelection(id);
        }
        catch (Exception e) when (e is AgentException or TimeoutException or IOException) { }
        finally
        {
            loading = false;
        }
    }

    void OnSnapshots(IReadOnlyList<JobSnapshot> jobs)
    {
        bool regroup = false, reload = false;
        foreach (var s in jobs)
        {
            if (!rows.TryGetValue(s.Id, out var row))
            {
                reload = true;
                continue;
            }
            bool wasFinished = row.IsFinished, wasActive = row.IsActive;
            row.Update(s);
            if (row.IsActive != wasActive || row.IsFinished != wasFinished) regroup = true;
            // The final counts of a job that just finished come from the job list.
            if (row.IsFinished && !wasFinished) reload = true;
        }
        if (regroup) Place();
        if (reload && !reloadTimer.IsEnabled) reloadTimer.Start();
    }

    /// <summary>Puts each row in its group, newest first, keeping the selection.</summary>
    void Place()
    {
        changingSelection = true;
        Sync(active, rows.Values.Where(r => r.IsActive));
        Sync(paused, rows.Values.Where(r => r.IsPaused));
        Sync(history, rows.Values.Where(r => r.IsFinished));
        changingSelection = false;

        ActiveHeader.Visibility = active.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PausedHeader.Visibility = paused.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryHeader.Visibility = history.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearButton.IsEnabled = history.Count > 0;
        SelectInLists(selectedId);
    }

    static void Sync(ObservableCollection<JobRow> list, IEnumerable<JobRow> wanted)
    {
        var target = wanted.OrderByDescending(r => r.Id).ToList();
        for (int i = list.Count - 1; i >= 0; i--)
            if (!target.Contains(list[i])) list.RemoveAt(i);
        for (int i = 0; i < target.Count; i++)
        {
            int at = list.IndexOf(target[i]);
            if (at == i) continue;
            if (at >= 0) list.Move(at, i);
            else list.Insert(i, target[i]);
        }
    }

    void SelectInLists(long? id)
    {
        changingSelection = true;
        foreach (var list in new[] { ActiveList, PausedList, HistoryList })
        {
            var match = id is null ? null : ((IEnumerable<JobRow>)list.ItemsSource).FirstOrDefault(r => r.Id == id);
            list.SelectedItem = match;
        }
        changingSelection = false;
    }

    void OnListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (changingSelection || ((ListView)sender).SelectedItem is not JobRow row) return;
        ShowSelection(row.Id);
    }

    void ShowSelection(long? id)
    {
        selectedId = id;
        SelectInLists(id);
        if (id is { } jobId && rows.TryGetValue(jobId, out var row))
        {
            NoSelectionText.Visibility = Visibility.Collapsed;
            Details.Visibility = Visibility.Visible;
            Details.Show(row);
        }
        else
        {
            Details.Stop();
            Details.Visibility = Visibility.Collapsed;
            NoSelectionText.Visibility = Visibility.Visible;
        }
    }

    async void OnClearClick(object sender, RoutedEventArgs e)
    {
        var ids = history.Select(r => r.Id).ToList();
        if (ids.Count == 0) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Remove {Format.Count(ids.Count, "finished job", "finished jobs")} from the list?",
            Content = "Copied and moved files are not touched. Only the record of the jobs is removed.",
            PrimaryButtonText = "Remove",
            CloseButtonText = "Keep",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        try
        {
            await window.Agent.RequestAsync<OkResponse>(new RemoveJobsRequest(ids));
            if (selectedId is { } sel && ids.Contains(sel)) ShowSelection(null);
            await ReloadAsync();
        }
        catch (Exception ex) when (ex is AgentException or TimeoutException or IOException) { }
    }
}
