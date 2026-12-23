using System.Runtime.InteropServices;

namespace Kopiloom.Agent;

/// <summary>A hidden window that owns the tray icon and receives the session-ending messages.</summary>
/// <remarks>A message-only window would not get <c>WM_QUERYENDSESSION</c> or the taskbar's
/// <c>TaskbarCreated</c> broadcast, so this is an ordinary top-level window that is never shown.</remarks>
sealed unsafe partial class TrayWindow
{
    const uint WM_DESTROY = 0x0002, WM_CLOSE = 0x0010, WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016,
        WM_TIMER = 0x0113, WM_COMMAND = 0x0111, WM_LBUTTONDBLCLK = 0x0203, WM_RBUTTONUP = 0x0205, WM_APP = 0x8000;
    const uint TrayCallback = WM_APP + 1;
    const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_SHOWTIP = 0x80;
    const uint MF_STRING = 0, MF_GRAYED = 1, MF_SEPARATOR = 0x800, TPM_RIGHTBUTTON = 2, TPM_RETURNCMD = 0x100;
    const uint MB_YESNO = 4, MB_ICONQUESTION = 0x20, IDYES = 6;
    const int CmdPauseAll = 1, CmdResumeAll = 2, CmdExit = 3, CmdOpen = 4, CmdFirstJob = 100, MaxJobsInMenu = 10;

    [StructLayout(LayoutKind.Sequential)]
    struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public delegate* unmanaged<nint, uint, nint, nint, nint> lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground;
        public char* lpszMenuName, lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public nint hIcon;
        public fixed char szTip[128];
        public uint dwState, dwStateMask;
        public fixed char szInfo[256];
        public uint uVersion;
        public fixed char szInfoTitle[64];
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam, lParam;
        public uint time;
        public int ptX, ptY, lPrivate;
    }

    [LibraryImport("user32.dll", EntryPoint = "RegisterClassExW", SetLastError = true)]
    private static partial ushort RegisterClassEx(WNDCLASSEXW* wc);

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowEx(uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static partial nint DefWindowProc(nint hwnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "GetMessageW")]
    private static partial int GetMessage(MSG* msg, nint hwnd, uint min, uint max);

    [LibraryImport("user32.dll")]
    private static partial int TranslateMessage(MSG* msg);

    [LibraryImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static partial nint DispatchMessage(MSG* msg);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(nint hwnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial void PostQuitMessage(int code);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint hwnd);

    [LibraryImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShellNotifyIcon(uint message, NOTIFYICONDATAW* data);

    [LibraryImport("user32.dll", EntryPoint = "LoadIconW")]
    private static partial nint LoadIcon(nint instance, nint name);

    [LibraryImport("shell32.dll", EntryPoint = "ExtractIconExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint ExtractIconEx(string file, int index, nint* large, nint* small, uint count);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW")]
    private static partial nint GetModuleHandle(nint name);

    [LibraryImport("user32.dll")]
    private static partial nint CreatePopupMenu();

    [LibraryImport("user32.dll", EntryPoint = "AppendMenuW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AppendMenu(nint menu, uint flags, nint id, string? text);

    [LibraryImport("user32.dll")]
    private static partial int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint parameters);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyMenu(nint menu);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(POINT* point);

    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessage(string name);

    [LibraryImport("user32.dll")]
    private static partial nuint SetTimer(nint hwnd, nuint id, uint milliseconds, nint callback);

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(nint hwnd, string text, string caption, uint type);

    static TrayWindow? instance;

    readonly JobManager manager;
    readonly Action<string> startApp;
    readonly uint taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    nint hwnd, icon;

    /// <param name="startApp">Starts <c>Kopiloom.exe</c> with the given arguments.</param>
    public TrayWindow(JobManager manager, CancellationToken exit, Action<string> startApp)
    {
        this.manager = manager;
        this.startApp = startApp;
        instance = this;
        exit.Register(() => PostMessage(hwnd, WM_CLOSE, 0, 0));
    }

    /// <summary>Runs the message loop on the calling thread until the window closes.</summary>
    public void Run()
    {
        nint module = GetModuleHandle(0);
        fixed (char* className = "KopiloomAgentTray")
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &WndProc,
                hInstance = module,
                lpszClassName = className,
            };
            RegisterClassEx(&wc);
        }
        hwnd = CreateWindowEx(0, "KopiloomAgentTray", "Kopiloom agent", 0, 0, 0, 0, 0, 0, 0, module, 0);
        nint small = 0;
        if (Environment.ProcessPath is { } exe) ExtractIconEx(exe, 0, null, &small, 1);
        const nint IDI_APPLICATION = 32512;
        icon = small != 0 ? small : LoadIcon(0, IDI_APPLICATION);
        AddIcon();
        SetTimer(hwnd, 1, 1000, 0);

        MSG msg;
        while (GetMessage(&msg, 0, 0, 0) > 0)
        {
            TranslateMessage(&msg);
            DispatchMessage(&msg);
        }
    }

    NOTIFYICONDATAW IconData(uint flags)
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW),
            hWnd = hwnd,
            uID = 1,
            uFlags = flags,
            uCallbackMessage = TrayCallback,
            hIcon = icon,
        };
        string tip = Tooltip();
        for (int i = 0; i < tip.Length && i < 127; i++) data.szTip[i] = tip[i];
        return data;
    }

    string Tooltip()
    {
        int count = manager.RunningCount;
        return count == 0 ? "Kopiloom: nothing running"
            : $"Kopiloom: {count} job{(count == 1 ? "" : "s")} running, {manager.TotalSpeed / (1 << 20):0.0} MB/s";
    }

    void AddIcon()
    {
        var data = IconData(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        ShellNotifyIcon(NIM_ADD, &data);
    }

    void UpdateIcon()
    {
        var data = IconData(NIF_TIP | NIF_SHOWTIP);
        ShellNotifyIcon(NIM_MODIFY, &data);
    }

    void RemoveIcon()
    {
        var data = IconData(0);
        ShellNotifyIcon(NIM_DELETE, &data);
    }

    void ShowMenu()
    {
        nint menu = CreatePopupMenu();
        AppendMenu(menu, MF_STRING | MF_GRAYED, 0, Tooltip());
        AppendMenu(menu, MF_SEPARATOR, 0, null);
        var jobs = manager.GetSnapshots(null).Where(j => !j.IsFinished).OrderByDescending(j => j.Status == Protocol.JobStatus.Running).ThenBy(j => j.Id)
            .Take(MaxJobsInMenu).ToList();
        for (int i = 0; i < jobs.Count; i++)
            AppendMenu(menu, MF_STRING, CmdFirstJob + i, MenuText(jobs[i]));
        if (jobs.Count > 0) AppendMenu(menu, MF_SEPARATOR, 0, null);
        AppendMenu(menu, MF_STRING, CmdOpen, "Open Kopiloom");
        AppendMenu(menu, MF_SEPARATOR, 0, null);
        AppendMenu(menu, MF_STRING, CmdPauseAll, "Pause all");
        AppendMenu(menu, MF_STRING, CmdResumeAll, "Resume all");
        AppendMenu(menu, MF_SEPARATOR, 0, null);
        AppendMenu(menu, MF_STRING, CmdExit, "Exit");
        POINT point;
        GetCursorPos(&point);
        // Without this the menu does not close when the user clicks elsewhere.
        SetForegroundWindow(hwnd);
        int command = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD, point.X, point.Y, hwnd, 0);
        DestroyMenu(menu);
        if (command >= CmdFirstJob && command - CmdFirstJob < jobs.Count)
        {
            startApp($"--show {jobs[command - CmdFirstJob].Id}");
            return;
        }
        switch (command)
        {
            case CmdOpen:
                startApp("");
                break;
            case CmdPauseAll:
                manager.Pause(null);
                break;
            case CmdResumeAll:
                try { manager.Resume(null); } catch (InvalidOperationException) { }
                break;
            case CmdExit:
                int count = manager.RunningCount;
                if (count == 0 || MessageBox(hwnd, $"Kopiloom is running {count} job{(count == 1 ? "" : "s")}. Pause and exit?\n\nResume later from the Kopiloom app.",
                        "Kopiloom", MB_YESNO | MB_ICONQUESTION) == IDYES)
                    PostMessage(hwnd, WM_CLOSE, 0, 0);
                break;
        }
    }

    /// <summary>A job as one menu line, such as "Copying rea · 45%" or "Copying rea · counting files".</summary>
    static string MenuText(Protocol.JobSnapshot s)
    {
        bool move = s.Operation == Protocol.JobOperation.Move;
        string what = s.Sources.Count == 1 ? Path.GetFileName(s.Sources[0].TrimEnd('\\')) is { Length: > 0 } leaf ? leaf : s.Sources[0] : $"{s.Sources.Count} items";
        string state = s.Status switch
        {
            Protocol.JobStatus.Queued => "queued",
            Protocol.JobStatus.Paused or Protocol.JobStatus.PausedDiskFull => "paused",
            Protocol.JobStatus.Interrupted => "interrupted",
            _ when s.ConflictCount > 0 => "waiting for you",
            _ when s.WaitingFor is not null => "waiting for the network",
            _ when !s.ScanComplete => "counting files",
            _ => s.TotalBytes > 0 ? $"{100.0 * s.DoneBytes / s.TotalBytes:0}%" : "starting",
        };
        string verb = s.Status == Protocol.JobStatus.Running ? (move ? "Moving" : "Copying") : (move ? "Move" : "Copy");
        // An ampersand in a menu item marks the next letter as its access key.
        return $"{verb} {what} · {state}".Replace("&", "&&");
    }

    [UnmanagedCallersOnly]
    static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            if (instance is { } self) return self.Handle(hwnd, msg, wParam, lParam);
        }
        catch (Exception e)
        {
            Log.Write($"Tray window: {e}");
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    nint Handle(nint window, uint msg, nint wParam, nint lParam)
    {
        if (msg == taskbarCreated)
        {
            AddIcon();
            return 0;
        }
        switch (msg)
        {
            case TrayCallback when (uint)lParam == WM_RBUTTONUP:
                ShowMenu();
                return 0;
            case TrayCallback when (uint)lParam == WM_LBUTTONDBLCLK:
                startApp("");
                return 0;
            case WM_TIMER:
                UpdateIcon();
                return 0;
            case WM_QUERYENDSESSION:
                return 1;
            case WM_ENDSESSION when wParam != 0:
                Log.Write("Windows is ending the session; stopping jobs so they resume at the next logon.");
                manager.StopAllAsync(keepActive: true).Wait(TimeSpan.FromSeconds(5));
                return 0;
            case WM_CLOSE:
                RemoveIcon();
                DestroyWindow(window);
                return 0;
            case WM_DESTROY:
                PostQuitMessage(0);
                return 0;
        }
        return DefWindowProc(window, msg, wParam, lParam);
    }
}
