using System.Diagnostics;
using System.Runtime.InteropServices;
using Kopiloom.Protocol;

namespace Kopiloom.Agent;

/// <summary><c>Kopiloom.Agent.exe --shell …</c>, run by Explorer's menu entries: passes one item to the running agent
/// and exits.</summary>
static partial class ShellCommand
{
    const uint MB_OK = 0, MB_ICONWARNING = 0x30;

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(nint hwnd, string text, string caption, uint type);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);

    /// <param name="args"><c>pick copy|move &lt;path&gt;</c>, <c>clip copy|cut &lt;path&gt;</c> or <c>paste &lt;folder&gt;</c>.</param>
    public static int Run(string[] args)
    {
        try
        {
            return RunAsync(args).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is AgentException or IOException or TimeoutException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox(0, e.Message, "Kopiloom", MB_OK | MB_ICONWARNING);
            return 1;
        }
    }

    static async Task<int> RunAsync(string[] args)
    {
        if (args.Length < 2) return 2;
        string verb = args[0].ToLowerInvariant();
        string path = ExplorerMenu.CleanPath(args[^1]);
        bool move = args.Length > 2 && args[1].ToLowerInvariant() is "move" or "cut";
        var operation = move ? JobOperation.Move : JobOperation.Copy;

        using var client = await AgentProcess.ConnectOrStartAsync().ConfigureAwait(false);
        switch (verb)
        {
            case "pick":
                var answer = await client.RequestAsync<Response>(new PickDestinationRequest(operation, path)).ConfigureAwait(false);
                if (answer is PickDestinationResponse group) OpenPicker(group);
                return 0;
            case "clip":
                await client.RequestAsync<OkResponse>(new ClipboardRequest(operation, path)).ConfigureAwait(false);
                return 0;
            case "paste":
                var started = await client.RequestAsync<StartJobResponse>(new PasteRequest(path)).ConfigureAwait(false);
                StartApp($"--show {started.JobId}");
                return 0;
            default:
                return 2;
        }
    }

    /// <summary>Opens the app's destination picker with the items listed in a file, which the app deletes after reading:
    /// a large selection would not fit on a command line.</summary>
    static void OpenPicker(PickDestinationResponse group)
    {
        string folder = Path.Combine(Path.GetTempPath(), "Kopiloom");
        Directory.CreateDirectory(folder);
        string list = Path.Combine(folder, $"pick-{Guid.NewGuid():N}.txt");
        File.WriteAllLines(list, group.Paths);
        StartApp($"{(group.Operation == JobOperation.Move ? "--move-to" : "--copy-to")} \"@{list}\"");
    }

    static void StartApp(string arguments)
    {
        string app = Path.Combine(AppContext.BaseDirectory, "Kopiloom.exe");
        if (!File.Exists(app)) throw new IOException($"{app} was not found.");
        // Explorer let this process take the foreground; this passes that on to the app, which may already be running.
        const int AnyProcess = -1;
        AllowSetForegroundWindow(AnyProcess);
        using var _ = Process.Start(new ProcessStartInfo(app, arguments) { UseShellExecute = true });
    }
}
