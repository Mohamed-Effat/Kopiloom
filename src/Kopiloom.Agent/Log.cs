namespace Kopiloom.Agent;

/// <summary>One text file per day in the logs folder; files older than 14 days are deleted at start.</summary>
static class Log
{
    static readonly Lock Sync = new();
    static string folder = "";

    /// <summary>Next to the journal when <c>KOPILOOM_JOURNAL</c> is set, so tests keep their logs to themselves.</summary>
    public static void Init()
    {
        folder = Environment.GetEnvironmentVariable("KOPILOOM_JOURNAL") is { Length: > 0 } journal
            ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(journal))!, "logs")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kopiloom", "logs");
        Directory.CreateDirectory(folder);
        foreach (var old in new DirectoryInfo(folder).EnumerateFiles("agent-*.log").Where(f => f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-14)))
        {
            try { old.Delete(); } catch (IOException) { }
        }
    }

    public static void Write(string message)
    {
        if (folder.Length == 0) return;
        var now = DateTime.Now;
        lock (Sync)
        {
            try { File.AppendAllText(Path.Combine(folder, $"agent-{now:yyyy-MM-dd}.log"), $"{now:HH:mm:ss.fff}  {message}{Environment.NewLine}"); }
            catch (IOException) { }
        }
    }
}
