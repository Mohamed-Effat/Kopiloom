namespace Kopiloom.Setup;

/// <summary>What to install and where, from the window or the command line.</summary>
sealed class Options
{
    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kopiloom");

    public string Folder { get; set; } = DefaultFolder;
    public bool DesktopShortcut { get; set; } = true;
    public bool StartMenuShortcut { get; set; } = true;
    public bool StartAtSignIn { get; set; } = true;
    public bool ExplorerMenu { get; set; } = true;
    public bool Launch { get; set; } = true;
    public bool Silent { get; set; }
    public string? LogFile { get; set; }
    public bool Help { get; set; }

    /// <summary>A --no-… option was given, so the choices come from the command line.</summary>
    public bool ChoicesGiven { get; private set; }

    public const string Usage = """
        Kopiloom Setup

          KopiloomSetup.exe [options]

        With no options it shows the setup window. Options:
          --silent, -s                Install without any window, using the options below
          --install-dir <folder>      Where to install (default: %LocalAppData%\Kopiloom). Ignored when Kopiloom is
                                      already installed: it is updated where it is.
          --no-desktop-shortcut       Do not add a shortcut on the desktop
          --no-start-menu-shortcut    Do not add a shortcut in the Start menu
          --no-explorer-menu          Do not add Kopiloom to Explorer's right-click menu
          --no-autostart              Do not start Kopiloom at sign-in (needed to resume jobs after a restart)
          --no-launch                 Do not open Kopiloom when the install finishes
          --log <file>                Write the installer's log to this file
          --help, -h, /?              Show this help

        Exit code 0 means Kopiloom was installed; any other code means it was not.
        """;

    /// <exception cref="ArgumentException">An unknown option, or one missing its value.</exception>
    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--silent" or "-s" or "/s" or "/silent": o.Silent = true; break;
                case "--install-dir" or "--installto" or "-t": o.Folder = Path.GetFullPath(Value(args, ref i)); break;
                case "--no-desktop-shortcut": o.DesktopShortcut = false; o.ChoicesGiven = true; break;
                case "--no-start-menu-shortcut": o.StartMenuShortcut = false; o.ChoicesGiven = true; break;
                case "--no-explorer-menu": o.ExplorerMenu = false; o.ChoicesGiven = true; break;
                case "--no-autostart": o.StartAtSignIn = false; o.ChoicesGiven = true; break;
                case "--no-launch": o.Launch = false; break;
                case "--log" or "-l": o.LogFile = Path.GetFullPath(Value(args, ref i)); break;
                case "--help" or "-h" or "/?" or "/h": o.Help = true; break;
                default: throw new ArgumentException($"Unknown option {args[i]}.");
            }
        }
        return o;
    }

    static string Value(string[] args, ref int i) =>
        ++i < args.Length ? args[i] : throw new ArgumentException($"{args[i - 1]} needs a value.");
}
