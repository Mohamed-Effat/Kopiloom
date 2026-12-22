using System.IO.Enumeration;

namespace Kopiloom.Core;

readonly record struct ScanEntry(string Name, bool IsDir, bool IsReparsePoint, long Size, long LastWriteTicks, long CreationTicks, FileAttributes Attributes);

static class Scanner
{
    static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        ReturnSpecialDirectories = false,
    };

    /// <summary>Lists one directory, with each entry's size, times and attributes from the listing itself.</summary>
    public static List<ScanEntry> List(string directory) =>
        [.. new FileSystemEnumerable<ScanEntry>(directory, static (ref FileSystemEntry e) => new ScanEntry(
            e.FileName.ToString(),
            e.IsDirectory,
            (e.Attributes & FileAttributes.ReparsePoint) != 0,
            e.IsDirectory ? 0 : e.Length,
            e.LastWriteTimeUtc.UtcTicks,
            e.CreationTimeUtc.UtcTicks,
            e.Attributes), Options)];

    /// <summary>Reads one path; null when nothing is there.</summary>
    public static ScanEntry? Stat(string path)
    {
        var dir = new DirectoryInfo(path);
        if (dir.Exists)
            return new ScanEntry(dir.Name, true, (dir.Attributes & FileAttributes.ReparsePoint) != 0, 0,
                dir.LastWriteTimeUtc.Ticks, dir.CreationTimeUtc.Ticks, dir.Attributes);
        var file = new FileInfo(path);
        if (file.Exists)
            return new ScanEntry(file.Name, false, (file.Attributes & FileAttributes.ReparsePoint) != 0, file.Length,
                file.LastWriteTimeUtc.Ticks, file.CreationTimeUtc.Ticks, file.Attributes);
        return null;
    }
}
