using Kopiloom.Protocol;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;

namespace Kopiloom.App;

public partial class App : Application
{
    static DispatcherQueue? ui;
    static App? current;

    readonly string[] startArgs;
    AgentConnection? agent;
    MiniWindow? mini;
    DashboardWindow? dashboard;

    public App(string[] args)
    {
        startArgs = args;
        current = this;
        InitializeComponent();
    }

    /// <summary>The settings as last loaded or saved by this process.</summary>
    internal static KopiloomSettings Settings { get; private set; } = KopiloomSettings.Load();

    /// <summary>Raised when the theme setting changes.</summary>
    internal static event Action? ThemeChanged;

    /// <summary>Changes, saves and announces the settings; the agent rereads them.</summary>
    internal static void UpdateSettings(Action<KopiloomSettings> change)
    {
        var settings = KopiloomSettings.Load();
        change(settings);
        try
        {
            settings.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Settings = settings;
        if (current?.agent is { } a) _ = a.TrySendAsync(new ReloadSettingsRequest());
    }

    internal static void NotifyThemeChanged() => ThemeChanged?.Invoke();

    internal static void ApplyTheme(FrameworkElement root) => root.RequestedTheme = Settings.Theme switch
    {
        AppTheme.Light => ElementTheme.Light,
        AppTheme.Dark => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        ui = DispatcherQueue.GetForCurrentThread();
        Shortcuts.Apply(Settings);
        agent = new AgentConnection(ui);
        agent.Start();
        Handle(startArgs);
    }

    /// <summary>A second launch handed its arguments to this instance.</summary>
    public static void OnRedirected(AppActivationArguments e)
    {
        string commandLine = e.Kind == ExtendedActivationKind.Launch && e.Data is ILaunchActivatedEventArgs launch ? launch.Arguments : "";
        string[] args = Program.SplitArguments(commandLine);
        ui?.TryEnqueue(() => current?.Handle(args));
    }

    /// <param name="args">Nothing or <c>--dashboard</c> for the dashboard; <c>--show</c> for the small window, with a
    /// job number to show that job even if it has already finished;
    /// <c>--copy-to</c> or <c>--move-to</c> followed by the items, or by <c>@</c> and a file that lists them;
    /// or <c>--resume-at</c> followed by a UTC time in ticks.</param>
    void Handle(string[] args)
    {
        string first = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        switch (first)
        {
            case "--copy-to" or "--move-to" when args.Length > 1:
                var items = ReadItems(args[1..]);
                if (items.Count == 0) goto default;
                var picker = Mini();
                picker.AddDestinationPicker(first == "--copy-to" ? JobOperation.Copy : JobOperation.Move, items);
                Bring(picker);
                break;
            case "--resume-at" when args.Length > 1 && long.TryParse(args[1], out long ticks):
                var countdown = Mini();
                countdown.ShowCountdown(new DateTime(ticks, DateTimeKind.Utc));
                Bring(countdown);
                break;
            case "--show":
                var window = Mini();
                if (args.Length > 1 && long.TryParse(args[1], out long jobId)) window.ShowJob(jobId);
                Bring(window);
                break;
            default:
                Bring(Dashboard());
                break;
        }
    }

    /// <summary>The items themselves, or the lines of an <c>@file</c> written by the agent's Explorer command, which is
    /// deleted after reading.</summary>
    static List<string> ReadItems(string[] args)
    {
        if (args is [var single] && single.StartsWith('@'))
        {
            string list = single[1..];
            try
            {
                var lines = File.ReadAllLines(list).Where(l => l.Length > 0).ToList();
                File.Delete(list);
                return lines;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }
        return [.. args];
    }

    static void Bring(Window window)
    {
        window.Activate();
        NativeMethods.SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(window));
    }

    MiniWindow Mini()
    {
        if (mini is null)
        {
            mini = new MiniWindow(agent!);
            mini.Closed += (_, _) => mini = null;
        }
        return mini;
    }

    DashboardWindow Dashboard()
    {
        if (dashboard is null)
        {
            dashboard = new DashboardWindow(agent!);
            dashboard.Closed += (_, _) => dashboard = null;
            _ = Updater.CheckAutomaticallyAsync();
        }
        return dashboard;
    }

    /// <summary>Opens the dashboard, with a job selected when one is given.</summary>
    internal static void OpenDashboard(long? jobId = null)
    {
        if (current is null) return;
        var window = current.Dashboard();
        if (jobId is { } id) window.ShowJob(id);
        Bring(window);
    }

    /// <summary>Downloads the update, pauses running jobs so they resume after it, stops the agent and restarts.</summary>
    internal static async Task UpdateNowAsync(XamlRoot root)
    {
        if (current?.agent is not { } connection) return;
        int running = connection.LatestJobs.Count(j => j.Status is JobStatus.Running or JobStatus.Queued);
        if (running > 0)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = $"Pause {Format.Count(running, "job", "jobs")} and update?",
                Content = "Kopiloom restarts as the new version, and the jobs carry on from where they stopped.",
                PrimaryButtonText = "Pause and update",
                CloseButtonText = "Not now",
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        }
        await Updater.UpdateAndRestartAsync(async () =>
        {
            connection.Dispose();
            return await Task.Run(() => InstallHooks.StopAgent(keepJobsActive: true));
        });
    }
}
