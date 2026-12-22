using System.Diagnostics;
using Kopiloom.Core.Tests;
using Kopiloom.Protocol;

namespace Kopiloom.Agent.Tests;

/// <summary>A real agent process with its own pipe and journal, so tests never touch the user's jobs.</summary>
public sealed class AgentHost : IDisposable
{
    readonly string journalPath;
    Process? process;

    public string PipeName { get; } = "kopiloom-test-" + Guid.NewGuid().ToString("N")[..12];

    public AgentHost(TempFolder temp)
    {
        journalPath = temp.Sub("journal.db");
        SettingsPath = temp.Sub("settings.json");
    }

    /// <summary>The agent's own settings file, so tests never read the user's.</summary>
    public string SettingsPath { get; }

    public void WriteSettings(KopiloomSettings settings) => settings.Save(SettingsPath);

    /// <summary><c>KOPILOOM_AGENT</c> when set (such as a NativeAOT build in dist\), otherwise the agent's build output.</summary>
    static string ExePath
    {
        get
        {
            if (Environment.GetEnvironmentVariable("KOPILOOM_AGENT") is { Length: > 0 } custom) return custom;
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Kopiloom.slnx"))) dir = dir.Parent;
            string configuration = AppContext.BaseDirectory.Contains(@"\Debug\", StringComparison.OrdinalIgnoreCase) ? "Debug" : "Release";
            return Path.Combine(dir!.FullName, "src", "Kopiloom.Agent", "bin", configuration, "net10.0-windows", "win-x64", "Kopiloom.Agent.exe");
        }
    }

    /// <param name="logon">Starts the agent as at logon, so it waits 10 seconds before resuming jobs.</param>
    public void Start(bool logon = false)
    {
        var info = new ProcessStartInfo(ExePath, logon ? "--no-tray --logon" : "--no-tray") { UseShellExecute = false, CreateNoWindow = true };
        info.Environment["KOPILOOM_PIPE"] = PipeName;
        info.Environment["KOPILOOM_JOURNAL"] = journalPath;
        info.Environment["KOPILOOM_SETTINGS"] = SettingsPath;
        info.Environment["KOPILOOM_TEST_NO_RENAME"] = "1";
        process = Process.Start(info)!;
    }

    /// <summary>Ends the agent at once, as a crash or a power cut would.</summary>
    public void Kill()
    {
        if (process is { HasExited: false })
        {
            process.Kill();
            process.WaitForExit();
        }
        process?.Dispose();
        process = null;
    }

    public bool HasExited => process is null || process.HasExited;

    public async Task<AgentClient> ConnectAsync()
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (true)
        {
            try { return await AgentClient.ConnectAsync(TimeSpan.FromMilliseconds(500), PipeName); }
            catch (TimeoutException) when (DateTime.UtcNow < deadline && !HasExited) { }
        }
    }

    /// <summary>Asks for a job's state until it stops, or fails the test after the timeout.</summary>
    public static async Task<JobInfo> WaitForAsync(AgentClient client, long id, Func<JobStatus, bool> until, int timeoutSeconds = 90)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(timeoutSeconds);
        while (true)
        {
            var job = (await client.RequestAsync<JobsResponse>(new ListJobsRequest())).Jobs.Single(j => j.Id == id);
            if (until(job.Status)) return job;
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Job {id} is still {job.Status} after {timeoutSeconds} s.");
            await Task.Delay(50);
        }
    }

    public static bool Finished(JobStatus s) => s is JobStatus.Done or JobStatus.DoneWithErrors or JobStatus.Cancelled;

    public void Dispose() => Kill();
}
