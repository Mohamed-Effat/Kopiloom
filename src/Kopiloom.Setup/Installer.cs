using System.Diagnostics;
using System.Text;
using Kopiloom.Protocol;
using Microsoft.Win32;

namespace Kopiloom.Setup;

/// <summary>Runs Velopack's Setup.exe, which travels at the end of this program, and applies the user's options.</summary>
static class Installer
{
    const string Trailer = "KOPISETP";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Kopiloom";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>The folder of an existing install, from the entry Windows lists in Installed apps.</summary>
    public static string? InstalledFolder
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
            return key?.GetValue("InstallLocation") is string folder && File.Exists(Path.Combine(folder, "Update.exe")) ? folder : null;
        }
    }

    /// <summary>Sets the choices to what an existing install has now: its shortcuts, its sign-in entry and its menu setting.</summary>
    public static void ReadCurrentChoices(Options options)
    {
        options.DesktopShortcut = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Kopiloom.lnk"));
        options.StartMenuShortcut = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Kopiloom.lnk"));
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey))
            options.StartAtSignIn = run?.GetValue("Kopiloom") is string;
        options.ExplorerMenu = KopiloomSettings.Load().ExplorerMenu;
    }

    /// <summary>Where Velopack's Setup.exe sits in this program's file: appended to it, followed by its length and a marker.</summary>
    static (long Offset, long Length)? FindPayload(FileStream self)
    {
        if (self.Length < 16) return null;
        Span<byte> tail = stackalloc byte[16];
        self.Seek(-16, SeekOrigin.End);
        self.ReadExactly(tail);
        if (Encoding.ASCII.GetString(tail[8..]) != Trailer) return null;
        long length = BitConverter.ToInt64(tail[..8]);
        long offset = self.Length - 16 - length;
        return length > 0 && offset > 0 ? (offset, length) : null;
    }

    public static bool HasPayload
    {
        get
        {
            using var self = File.OpenRead(Environment.ProcessPath!);
            return FindPayload(self) is not null;
        }
    }

    /// <exception cref="InstallException">The install did not finish; the message says why.</exception>
    public static void Install(Options options, Action<string> status)
    {
        string? existing = InstalledFolder;
        string folder = existing ?? options.Folder;

        status("Saving your choices…");
        var settings = KopiloomSettings.Load();
        settings.ExplorerMenu = options.ExplorerMenu;
        settings.DesktopShortcut = options.DesktopShortcut;
        settings.StartMenuShortcut = options.StartMenuShortcut;
        settings.Save();

        if (existing is not null)
        {
            status("Pausing running jobs; they carry on after the install…");
            StopAgent(existing);
        }

        status("Unpacking…");
        string temp = Path.Combine(Path.GetTempPath(), "Kopiloom-setup-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            string setup = Path.Combine(temp, "Kopiloom-win-Setup.exe");
            using (var self = File.OpenRead(Environment.ProcessPath!))
            {
                var (offset, length) = FindPayload(self) ?? throw new InstallException("This setup program is incomplete. Download it again.");
                self.Seek(offset, SeekOrigin.Begin);
                using var output = File.Create(setup);
                CopyBytes(self, output, length);
            }

            status(existing is null ? "Installing Kopiloom…" : "Updating Kopiloom…");
            var start = new ProcessStartInfo(setup) { UseShellExecute = false };
            start.ArgumentList.Add("--silent");
            start.ArgumentList.Add("--installto");
            start.ArgumentList.Add(folder);
            if (options.LogFile is { } log)
            {
                start.ArgumentList.Add("--log");
                start.ArgumentList.Add(log);
            }
            using var process = Process.Start(start) ?? throw new InstallException("The installer could not start.");
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new InstallException($"The install failed (code {process.ExitCode}).{(options.LogFile is null ? " Run setup again with --log <file> for details." : $" See {options.LogFile}.")}");
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        status("Finishing…");
        if (!options.DesktopShortcut) TryDelete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Kopiloom.lnk"));
        if (!options.StartMenuShortcut) TryDelete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Kopiloom.lnk"));
        // The install hook turns starting at sign-in on.
        if (!options.StartAtSignIn)
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            run?.DeleteValue("Kopiloom", throwOnMissingValue: false);
        }

        if (options.Launch)
        {
            string app = Path.Combine(folder, "current", "Kopiloom.exe");
            if (File.Exists(app)) using (Process.Start(new ProcessStartInfo(app) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(app) })) { }
        }
    }

    static void CopyBytes(Stream from, Stream to, long count)
    {
        var buffer = new byte[1 << 20];
        while (count > 0)
        {
            int n = from.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
            if (n == 0) throw new InstallException("This setup program is incomplete. Download it again.");
            to.Write(buffer, 0, n);
            count -= n;
        }
    }

    /// <summary>Stops the agent of an existing install so its files can be replaced, leaving running jobs marked as running.</summary>
    static void StopAgent(string folder)
    {
        try
        {
            using var client = AgentClient.ConnectAsync(TimeSpan.FromMilliseconds(500)).GetAwaiter().GetResult();
            client.RequestAsync<OkResponse>(new ShutdownRequest(KeepJobsActive: true)).Wait(TimeSpan.FromSeconds(5));
        }
        catch (Exception e) when (e is TimeoutException or IOException or AgentException or AggregateException or UnauthorizedAccessException) { }

        string agent = Path.Combine(folder, "current", "Kopiloom.Agent.exe");
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(25);
        foreach (var process in Process.GetProcessesByName("Kopiloom.Agent"))
        {
            using (process)
            {
                try
                {
                    if (!string.Equals(process.MainModule?.FileName, agent, StringComparison.OrdinalIgnoreCase)) continue;
                    var left = deadline - DateTime.UtcNow;
                    if (left > TimeSpan.Zero) process.WaitForExit(left);
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
        }
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

sealed class InstallException(string message) : Exception(message);
