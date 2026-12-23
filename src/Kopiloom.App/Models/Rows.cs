using System.ComponentModel;
using Kopiloom.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Kopiloom.App.Models;

/// <summary>One top-level folder in the job details, updated in place so its bar does not start over and the list keeps
/// its scroll position.</summary>
public sealed class FolderRow : INotifyPropertyChanged
{
    public FolderRow(FolderProgress f)
    {
        Name = f.IsLooseFiles ? $"Files in {f.Name}" : f.Name;
        Update(f);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; }
    public double Percent { get; private set; }
    public bool ShowError { get; private set; }
    public string Counts { get; private set; } = "";

    internal void Update(FolderProgress f)
    {
        double percent = f.TotalBytes > 0 ? 100.0 * f.DoneBytes / f.TotalBytes : f.TotalFiles == f.DoneFiles ? 100 : 0;
        string counts = $"{f.DoneFiles:N0} of {Format.Count(f.TotalFiles, "file", "files")} · {Format.Size(f.DoneBytes)} of {Format.Size(f.TotalBytes)}"
                        + (f.FailedItems > 0 ? $" · {Format.Count(f.FailedItems, "error", "errors")}" : "");
        if (percent != Percent) { Percent = percent; Raise(nameof(Percent)); }
        if (f.FailedItems > 0 != ShowError) { ShowError = f.FailedItems > 0; Raise(nameof(ShowError)); }
        if (counts != Counts) { Counts = counts; Raise(nameof(Counts)); }
    }

    void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>What screen readers announce for the row.</summary>
    public override string ToString() => $"{Name}. {Counts}";
}

/// <summary>One file or folder in the job details' file list.</summary>
public sealed class FileRow(JobItem item)
{
    static Brush Resource(string key) => (Brush)Application.Current.Resources[key];

    internal JobItem Item { get; } = item;
    public string Path { get; } = item.Path;
    public string Glyph { get; } = item.Status switch
    {
        ItemStatus.Done => "\uE73E",
        ItemStatus.Skipped => "\uE8D8",
        ItemStatus.Failed => "\uEA39",
        ItemStatus.Copying => "\uE895",
        _ => "\uE823",
    };
    public Brush GlyphBrush { get; } = item.Status switch
    {
        ItemStatus.Failed => Resource("SystemFillColorCriticalBrush"),
        ItemStatus.Done => Resource("SystemFillColorSuccessBrush"),
        _ when item.Note == ItemNotesText.SourceChanged => Resource("SystemFillColorCautionBrush"),
        _ => Resource("TextFillColorSecondaryBrush"),
    };
    public string Detail { get; } = item.Status switch
    {
        ItemStatus.Failed => $"Failed: {item.Error ?? "unknown error"}",
        _ when item.Note is { } note => note,
        ItemStatus.Done => "Done",
        ItemStatus.Skipped => "Skipped",
        ItemStatus.Copying => "Copying",
        _ => "Not copied yet",
    };
    public Brush DetailBrush { get; } = item.Status == ItemStatus.Failed ? Resource("SystemFillColorCriticalBrush") : Resource("TextFillColorSecondaryBrush");
    public int DetailLines { get; } = item.Status == ItemStatus.Failed ? 3 : 1;
    public string Size { get; } = item.IsDir ? "Folder" : Format.Size(item.Size);

    /// <summary>What screen readers announce for the row.</summary>
    public override string ToString() => $"{Path}. {Detail.TrimEnd('.')}. {Size}";
}

/// <summary>Notes the engine leaves on files, as they arrive in <see cref="JobItem.Note"/>.</summary>
static class ItemNotesText
{
    public const string SourceChanged = "The source file changed while it was copied; the copy may not match its latest version.";
}
