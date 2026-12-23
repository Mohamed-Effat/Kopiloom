using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kopiloom.Protocol;

public enum AfterRestart
{
    /// <summary>Shows "Resuming in 10 s" with a way to stop it, then resumes.</summary>
    Countdown,
    Resume,
    /// <summary>Leaves the jobs paused until the user resumes them.</summary>
    Wait,
}

public enum AppTheme { System, Light, Dark }

/// <summary>The user's choices, kept in <c>%AppData%\Kopiloom\settings.json</c>. The app writes it; the agent reads it.</summary>
/// <remarks>Property names are stored in the file: add properties, do not rename them.</remarks>
public sealed class KopiloomSettings
{
    const int MaxRecent = 8;

    /// <summary>Destination folders of past jobs, newest first.</summary>
    public List<string> RecentDestinations { get; set; } = [];

    /// <summary>What the agent does at logon with jobs that a restart or shutdown interrupted.</summary>
    public AfterRestart AfterRestart { get; set; } = AfterRestart.Countdown;

    public bool KeepAwake { get; set; } = true;

    /// <summary>Workers for a new job; null lets the agent choose by the kind of source.</summary>
    public int? DefaultWorkers { get; set; }

    public bool VerifyByDefault { get; set; }

    public JobConflict DefaultConflict { get; set; } = JobConflict.Ask;

    /// <summary>The small window closes a few seconds after its jobs finish without errors.</summary>
    public bool CloseWhenDone { get; set; } = true;

    /// <summary>The Explorer menu entries are shown, apart from those in <see cref="HiddenMenuEntries"/>.</summary>
    public bool ExplorerMenu { get; set; } = true;

    /// <summary>Entries the user turned off, so entries added by later versions start shown.</summary>
    public List<MenuEntry> HiddenMenuEntries { get; set; } = [];

    /// <summary>A Kopiloom shortcut on the desktop; the app adds or removes it to match.</summary>
    public bool DesktopShortcut { get; set; } = true;

    /// <summary>A Kopiloom shortcut in the Start menu; the app adds or removes it to match.</summary>
    public bool StartMenuShortcut { get; set; } = true;

    public AppTheme Theme { get; set; }

    public bool CheckForUpdates { get; set; } = true;

    public DateTime? LastUpdateCheckUtc { get; set; }

    public bool IsMenuEntryShown(MenuEntry entry) => ExplorerMenu && !HiddenMenuEntries.Contains(entry);

    /// <summary><c>KOPILOOM_SETTINGS</c> when set, so tests keep their own file.</summary>
    public static string FilePath =>
        Environment.GetEnvironmentVariable("KOPILOOM_SETTINGS") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kopiloom", "settings.json");

    /// <summary>The saved settings, or the defaults when the file is missing or unreadable.</summary>
    /// <param name="path"><see cref="FilePath"/> when null.</param>
    public static KopiloomSettings Load(string? path = null)
    {
        try
        {
            using var stream = File.OpenRead(path ?? FilePath);
            return JsonSerializer.Deserialize(stream, SettingsJson.Default.KopiloomSettings) ?? new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    /// <summary>Writes to a temporary file and renames it over the old one, so a crash never leaves half a file.</summary>
    /// <param name="path"><see cref="FilePath"/> when null.</param>
    public void Save(string? path = null)
    {
        path ??= FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this, SettingsJson.Default.KopiloomSettings));
        File.Move(temp, path, overwrite: true);
    }

    public void AddRecentDestination(string folder)
    {
        RecentDestinations.RemoveAll(d => string.Equals(d, folder, StringComparison.OrdinalIgnoreCase));
        RecentDestinations.Insert(0, folder);
        if (RecentDestinations.Count > MaxRecent) RecentDestinations.RemoveRange(MaxRecent, RecentDestinations.Count - MaxRecent);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(KopiloomSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext;
