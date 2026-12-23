using Kopiloom.Core;
using Kopiloom.Protocol;

namespace Kopiloom.Agent;

static class Program
{
    /// <param name="args"><c>--logon</c> when started at logon: waits before resuming jobs.
    /// <c>--no-tray</c> runs without the tray icon, for tests. <c>--shell</c> runs an Explorer menu command and exits.</param>
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0].Equals("--shell", StringComparison.OrdinalIgnoreCase))
            return ShellCommand.Run(args[1..]);

        bool logon = args.Contains("--logon", StringComparer.OrdinalIgnoreCase);
        bool noTray = args.Contains("--no-tray", StringComparer.OrdinalIgnoreCase);

        using var single = new Mutex(true, $@"Local\Kopiloom-agent-{PipeConnection.PipeName}", out bool first);
        if (!first) return 0;

        Log.Init();
        Log.Write($"Agent {typeof(Program).Assembly.GetName().Version} started{(logon ? " at logon" : "")}, pid {Environment.ProcessId}.");
        try
        {
            using var journal = new Journal(Journal.DefaultPath);
            using var queries = new JournalQueries(journal.Path);
            using var keepAwake = new KeepAwake();
            var userSettings = new AgentSettings();
            // Tests move within one volume but need the copy-then-delete path, which a rename would skip.
            var settings = new EngineSettings { AllowRename = Environment.GetEnvironmentVariable("KOPILOOM_TEST_NO_RENAME") != "1" };
            using var manager = new JobManager(journal, queries, keepAwake, settings, userSettings, StartApp);
            using var exit = new CancellationTokenSource();
            bool keepJobsActive = false;
            var server = new PipeServer(manager, new ShellRequests(manager), userSettings, keep =>
            {
                keepJobsActive = keep;
                exit.Cancel();
            });
            var serving = server.RunAsync(exit.Token);

            _ = Task.Run(async () =>
            {
                try
                {
                    if (logon && manager.HasInterrupted)
                    {
                        switch (userSettings.Current.AfterRestart)
                        {
                            case AfterRestart.Countdown:
                                var resumeAt = DateTime.UtcNow + TimeSpan.FromSeconds(10);
                                StartApp($"--resume-at {resumeAt.Ticks}");
                                await Task.Delay(resumeAt - DateTime.UtcNow, exit.Token).ConfigureAwait(false);
                                break;
                            case AfterRestart.Wait:
                                Log.Write("Interrupted jobs stay paused until the user resumes them, as the settings ask.");
                                manager.Pause(null, interruptedOnly: true);
                                StartApp("--show");
                                return;
                        }
                    }
                    manager.ResumeInterrupted();
                }
                catch (OperationCanceledException) { }
            });

            if (noTray) exit.Token.WaitHandle.WaitOne();
            else new TrayWindow(manager, exit.Token, StartApp).Run();

            exit.Cancel();
            manager.StopAllAsync(keepActive: keepJobsActive).Wait(TimeSpan.FromSeconds(20));
            serving.Wait(TimeSpan.FromSeconds(2));
            Log.Write("Agent stopped.");
            return 0;
        }
        catch (Exception e)
        {
            Log.Write($"Agent failed: {e}");
            return 1;
        }
    }

    /// <summary>Starts <c>Kopiloom.exe</c> next to the agent, such as with <c>--resume-at</c> for the "Resuming in 10 s"
    /// card. The agent resumes the jobs itself at that time whether or not the app starts.</summary>
    static void StartApp(string arguments)
    {
        string app = Path.Combine(AppContext.BaseDirectory, "Kopiloom.exe");
        if (!File.Exists(app)) return;
        try
        {
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(app, arguments) { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Write($"Could not start the app ({arguments}): {e.Message}");
        }
    }
}
