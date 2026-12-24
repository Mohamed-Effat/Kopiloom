using System.Diagnostics;
using Kopiloom.Protocol;

namespace Kopiloom.App;

/// <summary>What Setup, updates and uninstall do besides copying files. Velopack runs each hook in a short-lived process
/// and exits straight after, so none of them may show UI.</summary>
static class InstallHooks
{
    public static void AfterInstall()
    {
        ExplorerMenu.Apply(KopiloomSettings.Load(), AgentProcess.ExePath);
        AgentProcess.SetAutostart(true);
        RefreshShellIcons();
    }

    /// <remarks>Shortcuts are kept to the settings when the app starts (<see cref="Shortcuts.Apply"/>), because Setup
    /// and updates make them again.</remarks>

    /// <summary>Registers the menu again in case this version changed its entries, and keeps the logon entry pointing here.</summary>
    public static void AfterUpdate()
    {
        ExplorerMenu.Apply(KopiloomSettings.Load(), AgentProcess.ExePath);
        if (AgentProcess.AutostartEnabled) AgentProcess.SetAutostart(true);
        RefreshShellIcons();
    }

    /// <summary>Tells Explorer to reload the icons it has cached.</summary>
    /// <remarks>The shortcuts, the Settings &gt; Apps entry and the Explorer menu all take their icon from
    /// <c>current\Kopiloom.exe</c> or <c>current\Kopiloom.Agent.exe</c>, paths that stay the same across versions.
    /// Explorer caches icons by path, so without this it keeps showing an earlier version's icon.</remarks>
    static void RefreshShellIcons() =>
        NativeMethods.SHChangeNotify(NativeMethods.SHCNE_ASSOCCHANGED, NativeMethods.SHCNF_IDLIST, 0, 0);

    /// <summary>Stops the agent, whose files the update replaces, leaving running jobs to resume after it.</summary>
    public static void BeforeUpdate() => StopAgent(keepJobsActive: true);

    /// <summary>Pauses every job, stops the agent and removes the menu and logon entries and the shortcuts. The journal and settings in
    /// <c>%AppData%\Kopiloom</c> stay, so a later install can carry on with paused jobs.</summary>
    public static void BeforeUninstall()
    {
        StopAgent(keepJobsActive: false);
        ExplorerMenu.UnregisterAll();
        AgentProcess.SetAutostart(false);
        Shortcuts.Set(Shortcuts.DesktopPath, present: false);
        Shortcuts.Set(Shortcuts.StartMenuPath, present: false);
    }

    /// <returns>False when the agent was still running after 25 seconds.</returns>
    public static bool StopAgent(bool keepJobsActive)
    {
        try
        {
            using var client = AgentClient.ConnectAsync(TimeSpan.FromMilliseconds(500)).GetAwaiter().GetResult();
            client.RequestAsync<OkResponse>(new ShutdownRequest(keepJobsActive)).Wait(TimeSpan.FromSeconds(5));
        }
        catch (Exception e) when (e is TimeoutException or IOException or AgentException or AggregateException or UnauthorizedAccessException) { }
        return WaitForAgentExit(TimeSpan.FromSeconds(25));
    }

    /// <summary>Waits for agents started from this folder to exit.</summary>
    public static bool WaitForAgentExit(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        foreach (var process in Process.GetProcessesByName("Kopiloom.Agent"))
        {
            using (process)
            {
                try
                {
                    if (!string.Equals(process.MainModule?.FileName, AgentProcess.ExePath, StringComparison.OrdinalIgnoreCase)) continue;
                    var left = deadline - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero || !process.WaitForExit(left)) return false;
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
        }
        return true;
    }
}
