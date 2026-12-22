using Kopiloom.Core;
using Kopiloom.Protocol;

namespace Kopiloom.Agent;

static class Program
{
    /// <param name="args"><c>--logon</c> when started at logon: waits before resuming jobs.
    /// <c>--no-tray</c> runs without the tray icon, for tests.</param>
    static int Main(string[] args)
    {
        bool logon = args.Contains("--logon", StringComparer.OrdinalIgnoreCase);
        bool noTray = args.Contains("--no-tray", StringComparer.OrdinalIgnoreCase);

        using var single = new Mutex(true, $@"Local\Kopiloom-agent-{PipeConnection.PipeName}", out bool first);
        if (!first) return 0;

        Log.Init();
        Log.Write($"Agent {typeof(Program).Assembly.GetName().Version} started{(logon ? " at logon" : "")}, pid {Environment.ProcessId}.");
        try
        {
            using var journal = new Journal(Journal.DefaultPath);
            using var keepAwake = new KeepAwake();
            // Tests move within one volume but need the copy-then-delete path, which a rename would skip.
            var settings = new EngineSettings { AllowRename = Environment.GetEnvironmentVariable("KOPILOOM_TEST_NO_RENAME") != "1" };
            using var manager = new JobManager(journal, keepAwake, settings);
            using var exit = new CancellationTokenSource();
            var server = new PipeServer(manager, exit.Cancel);
            var serving = server.RunAsync(exit.Token);

            _ = Task.Run(async () =>
            {
                try
                {
                    if (logon && manager.HasInterrupted)
                    {
                        var resumeAt = DateTime.UtcNow + TimeSpan.FromSeconds(10);
                        ShowCountdown(resumeAt);
                        await Task.Delay(resumeAt - DateTime.UtcNow, exit.Token).ConfigureAwait(false);
                    }
                    manager.ResumeInterrupted();
                }
                catch (OperationCanceledException) { }
            });

            if (noTray) exit.Token.WaitHandle.WaitOne();
            else new TrayWindow(manager, exit.Token).Run();

            exit.Cancel();
            manager.StopAllAsync(keepActive: false).Wait(TimeSpan.FromSeconds(20));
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

    /// <summary>Starts the app's "Resuming in 10 s" card; the agent resumes the jobs itself at that time
    /// whether or not the app starts.</summary>
    static void ShowCountdown(DateTime resumeAtUtc)
    {
        string app = Path.Combine(AppContext.BaseDirectory, "Kopiloom.exe");
        if (!File.Exists(app)) return;
        try
        {
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(app, $"--resume-at {resumeAtUtc.Ticks}") { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Write($"Could not start the app for the resume countdown: {e.Message}");
        }
    }
}
