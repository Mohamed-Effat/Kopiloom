using Microsoft.Win32;

namespace Kopiloom.Protocol;

/// <remarks>Stored by name in the settings file: add entries, do not rename them.</remarks>
public enum MenuEntry { CopyTo, MoveTo, Copy, Cut, PasteHere }

/// <summary>Kopiloom's entries in Explorer's classic right-click menu, registered for the current user only.</summary>
/// <remarks>Each entry runs <c>Kopiloom.Agent.exe --shell …</c>: the agent is a windowed program, so no console
/// flashes up, and it starts in a few milliseconds. Explorer runs the command once per selected item.</remarks>
public static class ExplorerMenu
{
    const string Classes = @"Software\Classes";
    const string KeyPrefix = "Kopiloom.";

    public static IReadOnlyList<MenuEntry> All { get; } = Enum.GetValues<MenuEntry>();

    public static string Label(MenuEntry entry) => entry switch
    {
        MenuEntry.CopyTo => "Kopiloom: Copy to…",
        MenuEntry.MoveTo => "Kopiloom: Move to…",
        MenuEntry.Copy => "Kopiloom: Copy",
        MenuEntry.Cut => "Kopiloom: Cut",
        _ => "Kopiloom: Paste here",
    };

    public static string Description(MenuEntry entry) => entry switch
    {
        MenuEntry.CopyTo => "On files and folders. Opens the small window to choose where to copy them.",
        MenuEntry.MoveTo => "On files and folders. Opens the small window to choose where to move them.",
        MenuEntry.Copy => "On files and folders. Remembers them for Kopiloom: Paste here.",
        MenuEntry.Cut => "On files and folders. Remembers them to be moved by Kopiloom: Paste here.",
        _ => "On a folder, a drive or the empty space in a folder. Copies or moves what was last chosen with Kopiloom: Copy or Cut.",
    };

    /// <summary>The registry classes an entry is added to, each with the placeholder Explorer fills with the path.</summary>
    static (string Class, string Placeholder)[] Targets(MenuEntry entry) => entry == MenuEntry.PasteHere
        ? [("Directory", "%1"), (@"Directory\Background", "%V"), ("Drive", "%1")]
        : [("*", "%1"), ("Directory", "%1")];

    static string Arguments(MenuEntry entry) => entry switch
    {
        MenuEntry.CopyTo => "pick copy",
        MenuEntry.MoveTo => "pick move",
        MenuEntry.Copy => "clip copy",
        MenuEntry.Cut => "clip cut",
        _ => "paste",
    };

    static string KeyPath(string cls, MenuEntry entry) => $@"{Classes}\{cls}\shell\{KeyPrefix}{entry}";

    static string Command(MenuEntry entry, string agentExe, string placeholder) =>
        $"\"{agentExe}\" --shell {Arguments(entry)} \"{placeholder}\"";

    /// <summary>Adds the entries the settings show and removes the others, with commands that run <paramref name="agentExe"/>.</summary>
    public static void Apply(KopiloomSettings settings, string agentExe)
    {
        foreach (var entry in All)
        {
            if (settings.IsMenuEntryShown(entry)) Register(entry, agentExe);
            else Unregister(entry);
        }
    }

    public static void Register(MenuEntry entry, string agentExe)
    {
        foreach (var (cls, placeholder) in Targets(entry))
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPath(cls, entry));
            key.SetValue("MUIVerb", Label(entry));
            key.SetValue("Icon", $"\"{agentExe}\",0");
            // Without it Explorer hides the entry when more than 15 items are selected.
            key.SetValue("MultiSelectModel", "Player");
            using var command = key.CreateSubKey("command");
            command.SetValue("", Command(entry, agentExe, placeholder));
        }
    }

    public static void Unregister(MenuEntry entry)
    {
        foreach (var (cls, _) in Targets(entry))
            Registry.CurrentUser.DeleteSubKeyTree(KeyPath(cls, entry), throwOnMissingSubKey: false);
    }

    public static void UnregisterAll()
    {
        foreach (var entry in All) Unregister(entry);
    }

    /// <summary>The entry is registered on every class it belongs to, and runs <paramref name="agentExe"/>.</summary>
    public static bool IsRegistered(MenuEntry entry, string agentExe) => Targets(entry).All(t =>
    {
        using var command = Registry.CurrentUser.OpenSubKey(KeyPath(t.Class, entry) + @"\command");
        return command?.GetValue("") is string value && value == Command(entry, agentExe, t.Placeholder);
    });

    public static bool IsAnyRegistered() => All.Any(entry => Targets(entry).Any(t =>
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath(t.Class, entry));
        return key is not null;
    }));

    /// <summary>The registry holds exactly the entries the settings show, each running <paramref name="agentExe"/>.</summary>
    public static bool Matches(KopiloomSettings settings, string agentExe) => All.All(entry =>
        settings.IsMenuEntryShown(entry) ? IsRegistered(entry, agentExe) : !Targets(entry).Any(t =>
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath(t.Class, entry));
            return key is not null;
        }));

    /// <summary>A path as Explorer passed it on the command line. A drive root arrives as <c>"D:\"</c>, whose
    /// backslash escapes the closing quote, so the program receives <c>D:"</c>.</summary>
    public static string CleanPath(string path)
    {
        string p = path.Trim().TrimEnd('"');
        return p.Length == 2 && p[1] == ':' ? p + "\\" : p;
    }
}
