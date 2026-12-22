using Kopiloom.Protocol;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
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

    public App(string[] args)
    {
        startArgs = args;
        current = this;
        InitializeComponent();
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        ui = DispatcherQueue.GetForCurrentThread();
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

    /// <param name="args">Nothing, <c>--copy-to</c> or <c>--move-to</c> followed by the items,
    /// or <c>--resume-at</c> followed by a UTC time in ticks.</param>
    void Handle(string[] args)
    {
        var window = Mini();
        string first = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        switch (first)
        {
            case "--copy-to" or "--move-to" when args.Length > 1:
                window.AddDestinationPicker(first == "--copy-to" ? JobOperation.Copy : JobOperation.Move, args[1..]);
                break;
            case "--resume-at" when args.Length > 1 && long.TryParse(args[1], out long ticks):
                window.ShowCountdown(new DateTime(ticks, DateTimeKind.Utc));
                break;
        }
        window.Activate();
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
}
