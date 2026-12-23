using System.Runtime.InteropServices;
using System.Text;
using Kopiloom.Protocol;

namespace Kopiloom.App;

/// <summary>The desktop and Start menu shortcuts. Setup makes both; the settings say which the user keeps.</summary>
static class Shortcuts
{
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLink;

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath([MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, nint data, uint flags);
        void GetIDList(out nint pidl);
        void SetIDList(nint pidl);
        void GetDescription([MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int max, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(nint hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPersistFile
    {
        void GetClassID(out Guid id);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string file, [MarshalAs(UnmanagedType.Bool)] bool remember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
    }

    public static string DesktopPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Kopiloom.lnk");

    public static string StartMenuPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Kopiloom.lnk");

    /// <summary>Adds or removes each shortcut to match the settings. Only for an installed copy: a build run from source or a
    /// portable folder leaves the shortcuts alone.</summary>
    public static void Apply(KopiloomSettings settings)
    {
        if (!Updater.IsInstalled) return;
        Set(DesktopPath, settings.DesktopShortcut);
        Set(StartMenuPath, settings.StartMenuShortcut);
    }

    public static void Set(string path, bool present)
    {
        try
        {
            if (!present) File.Delete(path);
            else if (!File.Exists(path)) Create(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException) { }
    }

    /// <summary>A shortcut to this Kopiloom.exe, as Setup makes it.</summary>
    static void Create(string path)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "Kopiloom.exe");
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(exe);
            link.SetWorkingDirectory(AppContext.BaseDirectory);
            link.SetIconLocation(exe, 0);
            link.SetDescription("Kopiloom");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            ((IPersistFile)link).Save(path, true);
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
    }
}
