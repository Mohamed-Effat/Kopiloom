using System.Text;
using Kopiloom.App.Models;
using Kopiloom.Protocol;

namespace Kopiloom.App;

/// <summary>A job's summary, folder table and failed files as Markdown.</summary>
static class Report
{
    public static string Build(JobRow job, JobDetails details, IReadOnlyList<FailedItem> failed)
    {
        var md = new StringBuilder();
        bool move = job.Operation == JobOperation.Move;
        md.AppendLine($"# Kopiloom job {job.Id}: {(move ? "move" : "copy")}");
        md.AppendLine();
        md.AppendLine($"- **Status:** {job.Describe()}");
        md.AppendLine($"- **From:** {string.Join(", ", job.Sources.Select(Code))}");
        md.AppendLine($"- **To:** {Code(job.Destination)}");
        md.AppendLine($"- **Started:** {job.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}");
        if (job.FinishedUtc is { } finished)
            md.AppendLine($"- **Finished:** {finished.ToLocalTime():yyyy-MM-dd HH:mm} (took {Format.Duration(finished - job.CreatedUtc)})");
        md.AppendLine($"- **Files:** {job.DoneFiles:N0} of {job.TotalFiles:N0} done, {Format.Size(job.DoneBytes)} of {Format.Size(job.TotalBytes)}");
        md.AppendLine($"- **Already there or skipped:** {job.SkippedFiles:N0}; **failed:** {job.FailedItems:N0}; **changed during copy:** {details.ChangedFiles:N0}");
        md.AppendLine($"- **Options:** {details.Workers} workers, {(details.Verify ? "verified" : "not verified")}, conflicts: {details.Conflict}");
        md.AppendLine();

        md.AppendLine("## Folders");
        md.AppendLine();
        md.AppendLine("| Folder | Files done | Size done | Failed |");
        md.AppendLine("|---|---:|---:|---:|");
        foreach (var f in details.Folders)
            md.AppendLine($"| {Cell(f.IsLooseFiles ? $"Files in {f.Name}" : f.Name)} | {f.DoneFiles:N0} / {f.TotalFiles:N0} | {Format.Size(f.DoneBytes)} / {Format.Size(f.TotalBytes)} | {f.FailedItems:N0} |");
        md.AppendLine();

        md.AppendLine("## Failed files");
        md.AppendLine();
        if (failed.Count == 0) md.AppendLine("None.");
        foreach (var item in failed) md.AppendLine($"- {Code(item.Path)}: {item.Error}");
        return md.ToString();
    }

    static string Code(string text) => $"`{text.Replace("`", "'")}`";

    static string Cell(string text) => text.Replace("|", "\\|");
}
