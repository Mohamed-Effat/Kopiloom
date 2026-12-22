using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Velopack;

namespace Kopiloom.App;

public static partial class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // Setup, updates and uninstall start the app with arguments of their own; Velopack runs the hook and exits.
        VelopackApp.Build()
            .OnAfterInstallFastCallback(_ => InstallHooks.AfterInstall())
            .OnAfterUpdateFastCallback(_ => InstallHooks.AfterUpdate())
            .OnBeforeUpdateFastCallback(_ => InstallHooks.BeforeUpdate())
            .OnBeforeUninstallFastCallback(_ => InstallHooks.BeforeUninstall())
            .Run();

        WinRT.ComWrappersSupport.InitializeComWrappers();

        var main = AppInstance.FindOrRegisterForKey("Kopiloom");
        if (!main.IsCurrent)
        {
            // This process may hold the right to take the foreground, from Explorer or the agent; the running
            // instance needs it to bring its window to the front.
            NativeMethods.AllowSetForegroundWindow((int)main.ProcessId);
            // Both calls run on a thread-pool (MTA) thread: activation arguments created on this STA
            // thread would need it to pump COM messages while it waits, which it cannot do yet.
            Task.Run(() => main.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs()).AsTask().Wait()).Wait();
            return 0;
        }
        main.Activated += (_, e) => App.OnRedirected(e);

        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App(args);
        });
        return 0;
    }

    [LibraryImport("shell32.dll", EntryPoint = "CommandLineToArgvW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CommandLineToArgv(string commandLine, out int count);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);

    /// <summary>Splits a command line the way Windows splits one for <c>Main</c>, leaving out the program path.</summary>
    public static unsafe string[] SplitArguments(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return [];
        nint argv = CommandLineToArgv(commandLine, out int count);
        if (argv == 0) return [];
        try
        {
            var all = new string[count];
            for (int i = 0; i < count; i++) all[i] = new string(((char**)argv)[i]);
            return all.Length > 0 && all[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? all[1..] : all;
        }
        finally
        {
            LocalFree(argv);
        }
    }
}
