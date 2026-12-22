namespace Kopiloom.App;

static class Format
{
    public static string Size(double bytes) => bytes switch
    {
        >= 1L << 40 => $"{bytes / (1L << 40):0.00} TB",
        >= 1L << 30 => $"{bytes / (1L << 30):0.00} GB",
        >= 1L << 20 => $"{bytes / (1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / 1024:0} KB",
        _ => $"{bytes:0} B",
    };

    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min"
        : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min"
        : $"{Math.Max(1, t.Seconds)} s";

    /// <summary>The last part of a path; for a drive root, the drive itself.</summary>
    public static string Leaf(string path)
    {
        string trimmed = path.TrimEnd('\\');
        string name = Path.GetFileName(trimmed);
        return name.Length > 0 ? name : path;
    }

    public static string Count(long n, string one, string many) => n == 1 ? $"1 {one}" : $"{n:N0} {many}";

    /// <summary>A past time in local time: the time alone for today, otherwise the date too.</summary>
    public static string When(DateTime utc)
    {
        var local = utc.ToLocalTime();
        return local.Date == DateTime.Today ? local.ToString("t") : local.ToString("d MMM yyyy, t");
    }
}
