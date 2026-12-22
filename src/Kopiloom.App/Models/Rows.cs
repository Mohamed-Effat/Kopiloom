using Kopiloom.Protocol;

namespace Kopiloom.App.Models;

/// <summary>One top-level folder in the job details.</summary>
public sealed class FolderRow(FolderProgress f)
{
    public string Name { get; } = f.IsLooseFiles ? $"Files in {f.Name}" : f.Name;
    public double Percent { get; } = f.TotalBytes > 0 ? 100.0 * f.DoneBytes / f.TotalBytes : f.TotalFiles == f.DoneFiles ? 100 : 0;
    public bool ShowError { get; } = f.FailedItems > 0;
    public string Counts { get; } =
        $"{f.DoneFiles:N0} of {Format.Count(f.TotalFiles, "file", "files")} · {Format.Size(f.DoneBytes)} of {Format.Size(f.TotalBytes)}"
        + (f.FailedItems > 0 ? $" · {Format.Count(f.FailedItems, "error", "errors")}" : "");

    /// <summary>What screen readers announce for the row.</summary>
    public override string ToString() => $"{Name}. {Counts}";
}

/// <summary>One file or folder in the job details' file list.</summary>
public sealed class FileRow(JobItem item)
{
    internal JobItem Item { get; } = item;
    public string Path { get; } = item.Path;
    public string Glyph { get; } = item.Status switch
    {
        ItemStatus.Done => "\uE73E",
        ItemStatus.Skipped => "\uE8D8",
        ItemStatus.Failed => "\uE783",
        ItemStatus.Copying => "\uE895",
        _ => "\uE823",
    };
    public string Detail { get; } = item.Error ?? item.Note ?? item.Status switch
    {
        ItemStatus.Done => "Done",
        ItemStatus.Skipped => "Skipped",
        ItemStatus.Copying => "Copying",
        ItemStatus.Failed => "Failed",
        _ => "Not copied yet",
    };
    public string Size { get; } = item.IsDir ? "Folder" : Format.Size(item.Size);

    /// <summary>What screen readers announce for the row.</summary>
    public override string ToString() => $"{Path}. {Detail}. {Size}";
}
