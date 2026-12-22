using Kopiloom.App.Pages;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace Kopiloom.App;

/// <summary>The large window: jobs and their details, new jobs, settings and About.</summary>
public sealed partial class DashboardWindow : Window
{
    readonly AgentConnection agent;
    long? pendingJob;

    internal DashboardWindow(AgentConnection agent)
    {
        this.agent = agent;
        InitializeComponent();
        WindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        string icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Kopiloom.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        string png = Path.Combine(AppContext.BaseDirectory, "Assets", "Kopiloom.png");
        if (File.Exists(png)) TitleIcon.Source = new BitmapImage(new Uri(png));
        SystemBackdrop = MicaController.IsSupported() ? new MicaBackdrop() : DesktopAcrylicController.IsSupported() ? new DesktopAcrylicBackdrop() : null;

        PlaceOnScreen();
        App.ApplyTheme(Root);
        App.ThemeChanged += OnThemeChanged;
        agent.ProblemChanged += OnProblemChanged;
        Updater.Changed += ShowUpdateState;
        Closed += (_, _) =>
        {
            App.ThemeChanged -= OnThemeChanged;
            agent.ProblemChanged -= OnProblemChanged;
            Updater.Changed -= ShowUpdateState;
        };
        Nav.SelectedItem = Nav.MenuItems[0];
        ShowUpdateState();
    }

    internal nint WindowHandle { get; }

    internal AgentConnection Agent => agent;

    void OnThemeChanged() => App.ApplyTheme(Root);

    void PlaceOnScreen()
    {
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        double scale = NativeMethods.GetDpiForWindow(WindowHandle) / 96.0;
        int width = Math.Min((int)(1180 * scale), area.Width - 40), height = Math.Min((int)(760 * scale), area.Height - 40);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
    }

    /// <summary>Opens the Jobs page with one job selected.</summary>
    public void ShowJob(long jobId)
    {
        if (Pages.Content is JobsPage jobs)
        {
            jobs.Select(jobId);
            return;
        }
        pendingJob = jobId;
        Nav.SelectedItem = Nav.MenuItems[0];
    }

    public void ShowPage(string tag)
    {
        var item = Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == tag);
        if (item is not null) Nav.SelectedItem = item;
    }

    void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem { Tag: string tag }) return;
        Pages.Content = tag switch
        {
            "new" => new NewJobPage(this),
            "settings" => new SettingsPage(this),
            "about" => new AboutPage(this),
            _ => new JobsPage(this, pendingJob),
        };
        pendingJob = null;
    }

    void OnProblemChanged(string? problem)
    {
        ProblemBar.Message = problem ?? "";
        ProblemBar.IsOpen = problem is not null;
        ProblemBar.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
    }

    bool updateBarDismissed;

    void ShowUpdateState()
    {
        bool show = Updater.Status is UpdateStatus.Available or UpdateStatus.Downloading && !updateBarDismissed;
        UpdateBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        UpdateBar.IsOpen = show;
        if (!show) return;
        UpdateBar.Title = $"Kopiloom {Updater.AvailableVersion} is available";
        UpdateBar.Message = Updater.Status == UpdateStatus.Downloading
            ? $"Downloading: {Updater.DownloadPercent}%. Kopiloom restarts when it is done, and jobs carry on."
            : "Running jobs are paused for the update and carry on after it.";
        UpdateBarButton.IsEnabled = Updater.Status == UpdateStatus.Available;
    }

    void OnUpdateBarClosed(InfoBar sender, InfoBarClosedEventArgs args) => updateBarDismissed = true;

    void OnUpdateBarClick(object sender, RoutedEventArgs e) => _ = App.UpdateNowAsync(Root.XamlRoot);
}
