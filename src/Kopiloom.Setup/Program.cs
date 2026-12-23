using System.Runtime.InteropServices;

namespace Kopiloom.Setup;

static partial class Program
{
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int processId);

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(nint hwnd, string text, string caption, uint type);

    /// <returns>0 when Kopiloom was installed; 1 when the install failed or was cancelled; 2 for a wrong option.</returns>
    [STAThread]
    static int Main(string[] args)
    {
        Options options;
        try
        {
            options = Options.Parse(args);
        }
        catch (ArgumentException e)
        {
            Report($"{e.Message}\n\n{Options.Usage}", silent: args.Any(a => a is "--silent" or "-s"));
            return 2;
        }
        if (options.Help)
        {
            Report(Options.Usage, silent: false);
            return 0;
        }
        if (!Installer.HasPayload)
        {
            Report("This setup program is incomplete. Download it again.", options.Silent);
            return 1;
        }

        if (!options.Silent) return new SetupWindow(options).Run() ? 0 : 1;
        try
        {
            Installer.Install(options, _ => { });
            return 0;
        }
        catch (Exception e) when (e is InstallException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Report(e.Message, silent: true);
            return 1;
        }
    }

    /// <summary>Writes to the console that started this program, if any; otherwise shows a message box, unless silent.</summary>
    static void Report(string text, bool silent)
    {
        const int ParentProcess = -1;
        if (AttachConsole(ParentProcess))
        {
            Console.Error.WriteLine();
            Console.Error.WriteLine(text);
        }
        else if (!silent) MessageBox(0, text, "Kopiloom Setup", 0x40);
    }
}
