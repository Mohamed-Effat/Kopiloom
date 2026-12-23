using System.Runtime.InteropServices;
using Kopiloom.App.Controls;
using Kopiloom.Protocol;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace Kopiloom.App;

/// <summary>The small window: a card per job, the logon countdown and the destination picker.</summary>
public sealed partial class MiniWindow : Window
{
    const double WidthDips = 440;
    const double MarginDips = 12;
    static readonly TimeSpan CloseAfter = TimeSpan.FromSeconds(8);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    readonly AgentConnection agent;
    readonly Dictionary<long, JobCard> cards = [];
    readonly DispatcherTimer closeTimer = new() { Interval = CloseAfter };
    readonly nint hwnd;
    CountdownCard? countdown;
    bool pointerInside, placed;

    internal MiniWindow(AgentConnection agent)
    {
        this.agent = agent;
        InitializeComponent();
        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
        }
        string icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Kopiloom.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        string png = Path.Combine(AppContext.BaseDirectory, "Assets", "Kopiloom.png");
        if (File.Exists(png)) TitleIcon.Source = new BitmapImage(new Uri(png));
        SystemBackdrop = MicaController.IsSupported() ? new MicaBackdrop()
            : DesktopAcrylicController.IsSupported() ? new DesktopAcrylicBackdrop()
            : null;

        App.ApplyTheme(Root);
        App.ThemeChanged += OnThemeChanged;
        closeTimer.Tick += (_, _) => { closeTimer.Stop(); if (CanAutoClose) Close(); };
        agent.Snapshots += OnSnapshots;
        agent.ProblemChanged += OnProblemChanged;
        Closed += (_, _) =>
        {
            agent.Snapshots -= OnSnapshots;
            agent.ProblemChanged -= OnProblemChanged;
            App.ThemeChanged -= OnThemeChanged;
            closeTimer.Stop();
            countdown?.Stop();
        };
        Root.Loaded += (_, _) =>
        {
            // The system draws the minimize and close buttons over the right end of the title row.
            CaptionSpace.Width = new GridLength(AppWindow.TitleBar.RightInset / Scale);
            FitToContent();
        };
        Refresh();
    }

    double Scale => GetDpiForWindow(hwnd) / 96.0;

    void OnThemeChanged() => App.ApplyTheme(Root);

    void OnDashboardClick(object sender, RoutedEventArgs e) => App.OpenDashboard();

    // ---- Content ----

    public void AddDestinationPicker(JobOperation operation, IReadOnlyList<string> items)
    {
        var card = new DestinationCard(operation, items, KopiloomSettings.Load().RecentDestinations, hwnd);
        card.Cancelled += c => RemoveCard(c);
        card.StartClicked += OnStartClicked;
        Cards.Children.Insert(0, card);
        Refresh();
    }

    public void ShowCountdown(DateTime resumeAtUtc)
    {
        if (countdown is not null || resumeAtUtc <= DateTime.UtcNow) return;
        countdown = new CountdownCard(resumeAtUtc);
        countdown.ResumeNow += c => { _ = SendAsync(new ResumeRequest(null, InterruptedOnly: true)); RemoveCountdown(); };
        countdown.NotNow += c => { _ = SendAsync(new PauseRequest(null, InterruptedOnly: true)); RemoveCountdown(); };
        countdown.Expired += c => RemoveCountdown();
        Cards.Children.Insert(0, countdown);
        Refresh();
    }

    /// <summary>Gives a job a card, even one that finished before this window saw it running.</summary>
    public void ShowJob(long jobId)
    {
        if (cards.ContainsKey(jobId)) return;
        AddJobCard(jobId, Cards.Children.Count);
        Refresh();
    }

    void RemoveCountdown()
    {
        if (countdown is null) return;
        countdown.Stop();
        RemoveCard(countdown);
        countdown = null;
    }

    async void OnStartClicked(DestinationCard card, StartJobRequest request)
    {
        try
        {
            var started = await agent.RequestAsync<StartJobResponse>(request);
            var settings = KopiloomSettings.Load();
            settings.AddRecentDestination(request.Destination);
            settings.Save();
            int index = Cards.Children.IndexOf(card);
            RemoveCard(card);
            if (!cards.ContainsKey(started.JobId)) AddJobCard(started.JobId, Math.Max(0, index));
        }
        catch (Exception e) when (e is AgentException or TimeoutException or IOException or UnauthorizedAccessException)
        {
            card.ShowError(e.Message);
        }
    }

    void OnSnapshots(IReadOnlyList<JobSnapshot> jobs)
    {
        foreach (var s in jobs)
        {
            if (!cards.TryGetValue(s.Id, out var card))
            {
                // A job that finished before this window saw it running, or an interrupted job the
                // countdown already stands for, gets no card of its own.
                if (s.IsFinished || (s.Status == JobStatus.Interrupted && countdown is not null)) continue;
                card = AddJobCard(s.Id, Cards.Children.Count);
            }
            card.Update(s);
        }
        countdown?.SetJobCount(jobs.Count(j => j.Status == JobStatus.Interrupted));
        Refresh();
    }

    JobCard AddJobCard(long id, int index)
    {
        var card = new JobCard(id);
        card.PauseClicked += c => _ = SendAsync(new PauseRequest(c.JobId));
        card.ResumeClicked += c => _ = SendAsync(new ResumeRequest(c.JobId));
        card.RetryClicked += c => _ = SendAsync(new RetryRequest(c.JobId));
        card.CancelClicked += OnCancelClicked;
        card.Dismissed += c => { cards.Remove(c.JobId); RemoveCard(c); };
        card.SizeMayHaveChanged += _ => FitToContent();
        card.DashboardClicked += c => App.OpenDashboard(c.JobId);
        card.ConflictAnswered += (c, item, choice, all) => _ = SendAsync(new ResolveConflictRequest(c.JobId, item, choice, all));
        cards[id] = card;
        Cards.Children.Insert(Math.Min(index, Cards.Children.Count), card);
        return card;
    }

    async void OnCancelClicked(JobCard card)
    {
        bool move = card.Last?.Operation == JobOperation.Move;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "Cancel this job?",
            Content = move ? "Files already moved stay at the destination; the rest stay where they are."
                           : "Files already copied stay at the destination.",
            PrimaryButtonText = "Cancel job",
            CloseButtonText = "Keep going",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await SendAsync(new CancelRequest(card.JobId));
    }

    async Task SendAsync(Request request)
    {
        try
        {
            await agent.RequestAsync<OkResponse>(request);
        }
        catch (Exception e) when (e is AgentException or TimeoutException or IOException)
        {
            OnProblemChanged(e.Message);
        }
    }

    void OnProblemChanged(string? problem)
    {
        ProblemBar.Message = problem ?? "";
        ProblemBar.IsOpen = problem is not null;
        ProblemBar.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        FitToContent();
    }

    void RemoveCard(UIElement card)
    {
        Cards.Children.Remove(card);
        Refresh();
    }

    void Refresh()
    {
        EmptyText.Visibility = Cards.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FitToContent();
        UpdateCloseTimer();
    }

    // ---- Closing by itself ----

    /// <summary>Every card is a finished job without errors, and nothing waits for the user.</summary>
    bool CanAutoClose =>
        App.Settings.CloseWhenDone && !pointerInside && countdown is null &&
        Cards.Children.All(c => c is JobCard { IsFinished: true, HasErrors: false }) &&
        (Cards.Children.Count > 0 || !ProblemBar.IsOpen);

    void UpdateCloseTimer()
    {
        if (CanAutoClose)
        {
            if (!closeTimer.IsEnabled) closeTimer.Start();
        }
        else closeTimer.Stop();
    }

    void OnPointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        pointerInside = true;
        closeTimer.Stop();
    }

    void OnPointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        pointerInside = false;
        UpdateCloseTimer();
    }

    // ---- Size and place ----

    /// <summary>Sizes the window to its content and keeps its bottom edge where it was; the first time,
    /// places it at the bottom right of the work area, by the tray.</summary>
    void FitToContent()
    {
        Root.Measure(new Windows.Foundation.Size(WidthDips, double.PositiveInfinity));
        double scale = Scale;
        // ResizeClient would add a caption strip the window does not draw, since the content extends into
        // the title bar; sizing the outer window by the frame borders alone gives the content exactly this size.
        int borderWidth = AppWindow.Size.Width - AppWindow.ClientSize.Width;
        int borderHeight = AppWindow.Size.Height - AppWindow.ClientSize.Height;
        var size = new SizeInt32((int)Math.Ceiling(WidthDips * scale) + borderWidth,
                                 (int)Math.Ceiling(Math.Max(Root.DesiredSize.Height, 120) * scale) + borderHeight);
        var before = AppWindow.Position;
        int oldHeight = AppWindow.Size.Height;
        AppWindow.Resize(size);

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int margin = (int)(MarginDips * scale);
        if (!placed)
        {
            placed = true;
            AppWindow.Move(new PointInt32(area.X + area.Width - AppWindow.Size.Width - margin, area.Y + area.Height - AppWindow.Size.Height - margin));
        }
        else if (oldHeight != size.Height)
        {
            int y = Math.Max(area.Y, before.Y + (oldHeight - size.Height));
            AppWindow.Move(new PointInt32(before.X, y));
        }
    }
}
