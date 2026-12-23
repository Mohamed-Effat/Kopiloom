using System.Runtime.InteropServices;

namespace Kopiloom.Setup;

/// <summary>The setup window: install folder, shortcuts, sign-in and Explorer menu choices, and progress.</summary>
sealed unsafe partial class SetupWindow
{
    const uint WS_OVERLAPPED = 0, WS_CAPTION = 0xC00000, WS_SYSMENU = 0x80000, WS_MINIMIZEBOX = 0x20000, WS_CHILD = 0x40000000,
        WS_VISIBLE = 0x10000000, WS_TABSTOP = 0x10000, WS_DISABLED = 0x8000000, WS_EX_CONTROLPARENT = 0x10000, WS_EX_CLIENTEDGE = 0x200;
    const uint BS_PUSHBUTTON = 0, BS_DEFPUSHBUTTON = 1, BS_AUTOCHECKBOX = 3, ES_AUTOHSCROLL = 0x80, SS_LEFT = 0, PBS_MARQUEE = 8;
    const uint WM_DESTROY = 2, WM_CLOSE = 0x10, WM_SETFONT = 0x30, WM_COMMAND = 0x111, WM_CTLCOLORSTATIC = 0x138, WM_CTLCOLORBTN = 0x135,
        WM_APP = 0x8000, BM_GETCHECK = 0xF0, BM_SETCHECK = 0xF1, PBM_SETMARQUEE = 0x400 + 10, BN_CLICKED = 0;
    const int SW_SHOW = 5, SW_HIDE = 0, COLOR_WINDOW = 5, ICC_PROGRESS_CLASS = 0x20, IDOK = 1, IDCANCEL = 2;
    const uint MsgStatus = WM_APP + 1, MsgDone = WM_APP + 2;
    const int IdFolder = 10, IdBrowse = 11, IdDesktop = 12, IdStartMenu = 13, IdSignIn = 14, IdMenu = 15;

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
    struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam, lParam;
        public uint time;
        public int x, y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct LOGFONTW
    {
        public int lfHeight, lfWidth, lfEscapement, lfOrientation, lfWeight;
        public byte lfItalic, lfUnderline, lfStrikeOut, lfCharSet, lfOutPrecision, lfClipPrecision, lfQuality, lfPitchAndFamily;
        public fixed char lfFaceName[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NONCLIENTMETRICSW
    {
        public uint cbSize;
        public int iBorderWidth, iScrollWidth, iScrollHeight, iCaptionWidth, iCaptionHeight;
        public LOGFONTW lfCaptionFont;
        public int iSmCaptionWidth, iSmCaptionHeight;
        public LOGFONTW lfSmCaptionFont;
        public int iMenuWidth, iMenuHeight;
        public LOGFONTW lfMenuFont, lfStatusFont, lfMessageFont;
        public int iPaddedBorderWidth;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct INITCOMMONCONTROLSEX { public uint dwSize, dwICC; }

    [StructLayout(LayoutKind.Sequential)]
    struct BROWSEINFOW
    {
        public nint hwndOwner, pidlRoot;
        public char* pszDisplayName, lpszTitle;
        public uint ulFlags;
        public nint lpfn, lParam;
        public int iImage;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [LibraryImport("user32.dll", EntryPoint = "RegisterClassExW")] private static partial ushort RegisterClassEx(WNDCLASSEXW* wc);
    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowEx(uint exStyle, string className, string? name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [LibraryImport("user32.dll", EntryPoint = "DefWindowProcW")] private static partial nint DefWindowProc(nint hwnd, uint msg, nint wParam, nint lParam);
    [LibraryImport("user32.dll", EntryPoint = "GetMessageW")] private static partial int GetMessage(MSG* msg, nint hwnd, uint min, uint max);
    [LibraryImport("user32.dll", EntryPoint = "IsDialogMessageW")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsDialogMessage(nint hwnd, MSG* msg);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TranslateMessage(MSG* msg);
    [LibraryImport("user32.dll", EntryPoint = "DispatchMessageW")] private static partial nint DispatchMessage(MSG* msg);
    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")] private static partial nint SendMessage(nint hwnd, uint msg, nint wParam, nint lParam);
    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PostMessage(nint hwnd, uint msg, nint wParam, nint lParam);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint hwnd, int cmd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial void PostQuitMessage(int code);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EnableWindow(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool enable);
    [LibraryImport("user32.dll", EntryPoint = "SetWindowTextW", StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowText(nint hwnd, string text);
    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW")] private static partial int GetWindowText(nint hwnd, char* text, int max);
    [LibraryImport("user32.dll", EntryPoint = "GetWindowTextLengthW")] private static partial int GetWindowTextLength(nint hwnd);
    [LibraryImport("user32.dll")] private static partial uint GetDpiForSystem();
    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoForDpi")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SystemParametersInfoForDpi(uint action, uint param, void* data, uint winIni, uint dpi);
    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SystemParametersInfo(uint action, uint param, void* data, uint winIni);
    [LibraryImport("user32.dll")] private static partial nint GetSysColorBrush(int index);
    [LibraryImport("user32.dll")] private static partial uint GetSysColor(int index);
    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)] private static partial int MessageBox(nint hwnd, string text, string caption, uint type);
    [LibraryImport("user32.dll", EntryPoint = "LoadCursorW")] private static partial nint LoadCursor(nint instance, nint id);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AdjustWindowRectExForDpi(RECT* rect, uint style, [MarshalAs(UnmanagedType.Bool)] bool menu, uint exStyle, uint dpi);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [LibraryImport("gdi32.dll", EntryPoint = "CreateFontIndirectW")] private static partial nint CreateFontIndirect(LOGFONTW* font);
    [LibraryImport("gdi32.dll")] private static partial int SetBkMode(nint hdc, int mode);
    [LibraryImport("gdi32.dll")] private static partial uint SetTextColor(nint hdc, uint color);
    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW")] private static partial nint GetModuleHandle(nint name);
    [LibraryImport("shell32.dll", EntryPoint = "ExtractIconExW", StringMarshalling = StringMarshalling.Utf16)] private static partial uint ExtractIconEx(string file, int index, nint* large, nint* small, uint count);
    [LibraryImport("comctl32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool InitCommonControlsEx(INITCOMMONCONTROLSEX* init);
    [LibraryImport("shell32.dll", EntryPoint = "SHBrowseForFolderW")] private static partial nint SHBrowseForFolder(BROWSEINFOW* info);
    [LibraryImport("shell32.dll", EntryPoint = "SHGetPathFromIDListW")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SHGetPathFromIDList(nint pidl, char* path);
    [LibraryImport("ole32.dll")] private static partial void CoTaskMemFree(nint memory);
    [LibraryImport("ole32.dll")] private static partial int OleInitialize(nint reserved);

    static SetupWindow? instance;

    readonly Options options;
    readonly string? installedFolder;
    readonly double scale;
    nint hwnd, font, titleFont, folderEdit, browseButton, desktopBox, startMenuBox, signInBox, menuBox, progress, statusText, installButton, cancelButton;
    readonly List<nint> editable = [];
    string status = "";
    string? error;
    bool installing, done;

    public SetupWindow(Options options)
    {
        this.options = options;
        installedFolder = Installer.InstalledFolder;
        // An update starts from what the user has now rather than from the defaults.
        if (installedFolder is not null && !options.ChoicesGiven) Installer.ReadCurrentChoices(options);
        scale = GetDpiForSystem() / 96.0;
        instance = this;
    }

    int S(double dips) => (int)Math.Round(dips * scale);

    /// <returns>True when Kopiloom was installed.</returns>
    public bool Run()
    {
        OleInitialize(0);
        var icc = new INITCOMMONCONTROLSEX { dwSize = (uint)sizeof(INITCOMMONCONTROLSEX), dwICC = ICC_PROGRESS_CLASS };
        InitCommonControlsEx(&icc);
        CreateFonts();

        nint module = GetModuleHandle(0);
        nint large = 0, small = 0;
        ExtractIconEx(Environment.ProcessPath!, 0, &large, &small, 1);
        fixed (char* className = "KopiloomSetup")
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &WndProc,
                hInstance = module,
                hIcon = large,
                hIconSm = small,
                hCursor = LoadCursor(0, 32512),
                hbrBackground = GetSysColorBrush(COLOR_WINDOW),
                lpszClassName = className,
            };
            RegisterClassEx(&wc);
        }

        const uint style = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX;
        hwnd = CreateWindowEx(WS_EX_CONTROLPARENT, "KopiloomSetup", installedFolder is null ? "Install Kopiloom" : "Update Kopiloom",
            style, 0, 0, S(500), S(400), 0, 0, module, 0);
        int contentHeight = CreateControls();

        // Size the window so its client area is exactly the content, then center it in the work area.
        var frame = new RECT { Right = S(ContentWidth), Bottom = S(contentHeight) };
        AdjustWindowRectExForDpi(&frame, style, false, WS_EX_CONTROLPARENT, GetDpiForSystem());
        int width = frame.Right - frame.Left, height = frame.Bottom - frame.Top;
        RECT work;
        SystemParametersInfo(0x30, 0, &work, 0);
        SetWindowPos(hwnd, 0, work.Left + (work.Right - work.Left - width) / 2, work.Top + (work.Bottom - work.Top - height) / 2, width, height, 0x14);
        ShowWindow(hwnd, SW_SHOW);
        SetForegroundWindow(hwnd);

        MSG msg;
        while (GetMessage(&msg, 0, 0, 0) > 0)
        {
            if (IsDialogMessage(hwnd, &msg)) continue;
            TranslateMessage(&msg);
            DispatchMessage(&msg);
        }
        return done && error is null;
    }

    void CreateFonts()
    {
        var metrics = new NONCLIENTMETRICSW { cbSize = (uint)sizeof(NONCLIENTMETRICSW) };
        SystemParametersInfoForDpi(0x29, metrics.cbSize, &metrics, 0, GetDpiForSystem());
        var body = metrics.lfMessageFont;
        font = CreateFontIndirect(&body);
        var title = body;
        title.lfHeight = (int)(body.lfHeight * 1.6);
        title.lfWeight = 600;
        titleFont = CreateFontIndirect(&title);
    }

    nint Add(string cls, string? text, uint style, int x, int y, int w, int h, int id = 0, uint exStyle = 0, nint useFont = 0)
    {
        nint control = CreateWindowEx(exStyle, cls, text, WS_CHILD | WS_VISIBLE | style, S(x), S(y), S(w), S(h), hwnd, id, GetModuleHandle(0), 0);
        SendMessage(control, WM_SETFONT, useFont == 0 ? font : useFont, 1);
        return control;
    }

    nint CheckBox(string text, int id, int y, bool on)
    {
        nint box = Add("BUTTON", text, BS_AUTOCHECKBOX | WS_TABSTOP, 24, y, 452, 22, id);
        SendMessage(box, BM_SETCHECK, on ? 1 : 0, 0);
        editable.Add(box);
        return box;
    }

    const int ContentWidth = 500;

    /// <returns>The height of the content, in DIPs.</returns>
    int CreateControls()
    {
        int y = 18;
        Add("STATIC", installedFolder is null ? "Install Kopiloom" : "Update Kopiloom", SS_LEFT, 24, y, 452, 32, useFont: titleFont);
        y += 40;
        Add("STATIC", "Copies and moves files and folders, and carries on from where it stopped after a dropped connection, a closed window or a restart.",
            SS_LEFT, 24, y, 452, 40);
        y += 52;

        Add("STATIC", "Install to", SS_LEFT, 24, y, 452, 18);
        y += 22;
        folderEdit = Add("EDIT", installedFolder ?? options.Folder, ES_AUTOHSCROLL | WS_TABSTOP | (installedFolder is null ? 0 : WS_DISABLED),
            24, y, 348, 26, IdFolder, WS_EX_CLIENTEDGE);
        browseButton = Add("BUTTON", "Browse…", BS_PUSHBUTTON | WS_TABSTOP | (installedFolder is null ? 0 : WS_DISABLED), 380, y - 1, 96, 28, IdBrowse);
        if (installedFolder is null) editable.AddRange([folderEdit, browseButton]);
        y += 32;
        if (installedFolder is not null)
        {
            Add("STATIC", "Kopiloom is already installed here, so it is updated in place. Your jobs and settings are kept.", SS_LEFT, 24, y, 452, 36);
            y += 40;
        }
        else y += 6;

        desktopBox = CheckBox("Add a shortcut on the desktop", IdDesktop, y, options.DesktopShortcut);
        startMenuBox = CheckBox("Add a shortcut in the Start menu", IdStartMenu, y += 26, options.StartMenuShortcut);
        signInBox = CheckBox("Start Kopiloom when I sign in, to carry on with jobs after a restart", IdSignIn, y += 26, options.StartAtSignIn);
        menuBox = CheckBox("Add Kopiloom to Explorer's right-click menu", IdMenu, y += 26, options.ExplorerMenu);
        y += 24;
        Add("STATIC", "The right-click menu entries can be changed at any time in Kopiloom's Settings.", SS_LEFT, 42, y, 434, 36);
        y += 40;

        progress = Add("msctls_progress32", null, PBS_MARQUEE, 24, y, 452, 6);
        ShowWindow(progress, SW_HIDE);
        statusText = Add("STATIC", "", SS_LEFT, 24, y + 12, 452, 36);
        y += 56;

        installButton = Add("BUTTON", installedFolder is null ? "Install" : "Update", BS_DEFPUSHBUTTON | WS_TABSTOP, 276, y, 96, 30, IDOK);
        cancelButton = Add("BUTTON", "Cancel", BS_PUSHBUTTON | WS_TABSTOP, 380, y, 96, 30, IDCANCEL);
        return y + 30 + 20;
    }

    static bool IsChecked(nint box) => SendMessage(box, BM_GETCHECK, 0, 0) == 1;

    static string TextOf(nint control)
    {
        int length = GetWindowTextLength(control);
        var buffer = new char[length + 1];
        fixed (char* p = buffer) GetWindowText(control, p, buffer.Length);
        return new string(buffer, 0, length);
    }

    void Browse()
    {
        var name = new char[260];
        fixed (char* display = name)
        fixed (char* title = "Choose the folder to install Kopiloom in. A Kopiloom folder is made inside it.")
        {
            var info = new BROWSEINFOW
            {
                hwndOwner = hwnd,
                pszDisplayName = display,
                lpszTitle = title,
                // BIF_RETURNONLYFSDIRS | BIF_NEWDIALOGSTYLE
                ulFlags = 0x1 | 0x40,
            };
            nint pidl = SHBrowseForFolder(&info);
            if (pidl == 0) return;
            var path = new char[32768];
            fixed (char* p = path)
            {
                if (SHGetPathFromIDList(pidl, p))
                {
                    string chosen = new(p);
                    if (!Path.GetFileName(chosen.TrimEnd('\\')).Equals("Kopiloom", StringComparison.OrdinalIgnoreCase))
                        chosen = Path.Combine(chosen, "Kopiloom");
                    SetWindowText(folderEdit, chosen);
                }
            }
            CoTaskMemFree(pidl);
        }
    }

    void StartInstall()
    {
        string folder = TextOf(folderEdit).Trim().Trim('"');
        if (installedFolder is null && !Path.IsPathFullyQualified(folder))
        {
            MessageBox(hwnd, "Enter a full folder path, such as C:\\Apps\\Kopiloom.", "Kopiloom Setup", 0x30);
            return;
        }
        options.Folder = installedFolder ?? Path.GetFullPath(folder);
        options.DesktopShortcut = IsChecked(desktopBox);
        options.StartMenuShortcut = IsChecked(startMenuBox);
        options.StartAtSignIn = IsChecked(signInBox);
        options.ExplorerMenu = IsChecked(menuBox);

        installing = true;
        foreach (nint control in editable) EnableWindow(control, false);
        EnableWindow(installButton, false);
        EnableWindow(cancelButton, false);
        ShowWindow(progress, SW_SHOW);
        SendMessage(progress, PBM_SETMARQUEE, 1, 30);
        var worker = new Thread(() =>
        {
            try
            {
                Installer.Install(options, text => { status = text; PostMessage(hwnd, MsgStatus, 0, 0); });
            }
            catch (Exception e) when (e is InstallException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                error = e.Message;
            }
            PostMessage(hwnd, MsgDone, 0, 0);
        }) { IsBackground = true };
        worker.Start();
    }

    void Finished()
    {
        installing = false;
        done = true;
        SendMessage(progress, PBM_SETMARQUEE, 0, 0);
        ShowWindow(progress, SW_HIDE);
        if (error is null)
        {
            DestroyWindow(hwnd);
            return;
        }
        SetWindowText(statusText, error);
        SetWindowText(cancelButton, "Close");
        EnableWindow(cancelButton, true);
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
            MessageBox(hwnd, e.Message, "Kopiloom Setup", 0x10);
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    nint Handle(nint window, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM_COMMAND when ((uint)wParam >> 16) == BN_CLICKED:
                switch ((int)(wParam & 0xFFFF))
                {
                    case IDOK when !installing && !done: StartInstall(); break;
                    case IDCANCEL when !installing: DestroyWindow(window); break;
                    case IdBrowse: Browse(); break;
                }
                return 0;
            case WM_CTLCOLORSTATIC or WM_CTLCOLORBTN:
                SetBkMode(wParam, 1);
                SetTextColor(wParam, GetSysColor(8));
                return GetSysColorBrush(COLOR_WINDOW);
            case MsgStatus:
                SetWindowText(statusText, status);
                return 0;
            case MsgDone:
                Finished();
                return 0;
            case WM_CLOSE when installing:
                return 0;
            case WM_DESTROY:
                PostQuitMessage(0);
                return 0;
        }
        return DefWindowProc(window, msg, wParam, lParam);
    }
}
