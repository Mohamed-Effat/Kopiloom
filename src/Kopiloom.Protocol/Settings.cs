using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kopiloom.Protocol;

/// <summary>The user's choices, kept in <c>%AppData%\Kopiloom\settings.json</c>.</summary>
/// <remarks>Property names are stored in the file: add properties, do not rename them.</remarks>
public sealed class KopiloomSettings
{
    const int MaxRecent = 8;

    /// <summary>Destination folders of past jobs, newest first.</summary>
    public List<string> RecentDestinations { get; set; } = [];

    /// <summary><c>KOPILOOM_SETTINGS</c> when set, so tests keep their own file.</summary>
    public static string FilePath =>
        Environment.GetEnvironmentVariable("KOPILOOM_SETTINGS") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kopiloom", "settings.json");

    /// <summary>The saved settings, or the defaults when the file is missing or unreadable.</summary>
    public static KopiloomSettings Load()
    {
        try
        {
            using var stream = File.OpenRead(FilePath);
            return JsonSerializer.Deserialize(stream, SettingsJson.Default.KopiloomSettings) ?? new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    /// <summary>Writes to a temporary file and renames it over the old one, so a crash never leaves half a file.</summary>
    public void Save()
    {
        string path = FilePath;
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

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(KopiloomSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext;
