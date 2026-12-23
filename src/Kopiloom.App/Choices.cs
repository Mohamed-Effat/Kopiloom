using Kopiloom.Protocol;
using Microsoft.UI.Xaml.Controls;

namespace Kopiloom.App;

/// <summary>The conflict policies as every page offers them, in one order and with one wording.</summary>
static class Choices
{
    static readonly (JobConflict Value, string Label)[] Conflicts =
    [
        (JobConflict.Ask, "Ask me for each file"),
        (JobConflict.Skip, "Skip the file"),
        (JobConflict.Overwrite, "Replace it"),
        (JobConflict.OverwriteIfOlder, "Replace it if it is older"),
        (JobConflict.KeepBoth, "Keep both (the copy gets a new name)"),
        (JobConflict.LeaveFailed, "Leave it and list the file as failed"),
    ];

    public const string VerifyHelp =
        "Reads each copy back and compares it with the original. Worth it for files that matter, or when a disk or the " +
        "network has given trouble before. Copying takes about twice as long.";

    public static void FillConflicts(ComboBox box, JobConflict selected)
    {
        box.Items.Clear();
        foreach (var (value, label) in Conflicts) box.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().First(i => (JobConflict)i.Tag == selected);
    }

    public static JobConflict SelectedConflict(ComboBox box) =>
        box.SelectedItem is ComboBoxItem { Tag: JobConflict value } ? value : JobConflict.Ask;

    public static string Describe(JobConflict conflict) => conflict switch
    {
        JobConflict.Ask => "ask for each file",
        JobConflict.Skip => "skip",
        JobConflict.Overwrite => "replace",
        JobConflict.OverwriteIfOlder => "replace if older",
        JobConflict.KeepBoth => "keep both",
        _ => "leave as failed",
    };
}
