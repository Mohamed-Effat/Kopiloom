using Kopiloom.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kopiloom.App.Controls;

/// <summary>Asks what to do about a file whose name is already taken at the destination: replace, skip or keep both,
/// for this file or for every such file of the job.</summary>
public sealed partial class ConflictPanel : UserControl
{
    long itemId;
    int count;

    public ConflictPanel() => InitializeComponent();

    /// <summary>The file the user answered about, the answer, and whether it holds for every such file of the job.</summary>
    public event Action<long, JobConflict, bool>? Answered;

    /// <summary>Shows the job's first waiting file; hides the panel when none waits.</summary>
    internal void Show(int waiting, ConflictQuestion? question)
    {
        Visibility = question is null ? Visibility.Collapsed : Visibility.Visible;
        if (question is null) return;
        if (question.ItemId != itemId || waiting != count)
        {
            itemId = question.ItemId;
            count = waiting;
            QuestionText.Text = $"â€œ{Path.GetFileName(question.Path)}â€ is already there";
            WhereText.Text = $"in {Path.GetDirectoryName(question.Destination)}";
            ToolTipService.SetToolTip(WhereText, question.Destination);
            bool sourceNewer = question.SourceLastWriteUtc > question.DestinationLastWriteUtc;
            bool same = question.SourceLastWriteUtc == question.DestinationLastWriteUtc;
            SourceText.Text = Describe(question.SourceSize, question.SourceLastWriteUtc, !same && sourceNewer);
            DestinationText.Text = Describe(question.DestinationSize, question.DestinationLastWriteUtc, !same && !sourceNewer);
            ForAllBox.Content = waiting switch
            {
                1 => "Do the same for any later files",
                2 => "Do the same for the other file and any later ones",
                _ => $"Do the same for the other {waiting - 1:N0} files and any later ones",
            };
            ForAllBox.Visibility = Visibility.Visible;
        }
    }

    static string Describe(long size, DateTime lastWriteUtc, bool newer) =>
        $"{Format.Size(size)} Â· changed {lastWriteUtc.ToLocalTime():d MMM yyyy, HH:mm}{(newer ? " Â· newer" : "")}";

    void Answer(JobConflict choice) => Answered?.Invoke(itemId, choice, ForAllBox.IsChecked == true);

    void OnReplaceClick(object sender, RoutedEventArgs e) => Answer(JobConflict.Overwrite);

    void OnSkipClick(object sender, RoutedEventArgs e) => Answer(JobConflict.Skip);

    void OnKeepBothClick(object sender, RoutedEventArgs e) => Answer(JobConflict.KeepBoth);
}
