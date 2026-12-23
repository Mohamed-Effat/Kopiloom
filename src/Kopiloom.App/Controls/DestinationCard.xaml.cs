using Kopiloom.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kopiloom.App.Controls;

/// <summary>"Copy to…" and "Move to…": choose a destination from the recent ones or with the folder picker.</summary>
public sealed partial class DestinationCard : UserControl
{
    readonly nint windowHandle;
    string? destination;

    public DestinationCard(JobOperation operation, IReadOnlyList<string> items, IReadOnlyList<string> recent, nint windowHandle)
    {
        Operation = operation;
        Items = items;
        this.windowHandle = windowHandle;
        InitializeComponent();

        string what = items.Count == 1 ? Format.Leaf(items[0]) : $"{items.Count:N0} items";
        TitleText.Text = $"{(operation == JobOperation.Move ? "Move" : "Copy")} {what}";
        string? parent = Path.GetDirectoryName(items[0].TrimEnd('\\'));
        FromText.Text = parent is null ? "" : $"from {parent}";
        StartButton.Content = operation == JobOperation.Move ? "Move" : "Copy";
        RecentList.Show(recent);
        RecentList.Chosen += Choose;
        var settings = App.Settings;
        Choices.FillConflicts(ConflictBox, settings.DefaultConflict);
        VerifyBox.IsChecked = settings.VerifyByDefault;
        VerifyHelpText.Text = Choices.VerifyHelp;
    }

    internal JobOperation Operation { get; }

    internal IReadOnlyList<string> Items { get; }

    internal event Action<DestinationCard, StartJobRequest>? StartClicked;

    public event Action<DestinationCard>? Cancelled;

    public void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
        StartButton.IsEnabled = destination is not null;
    }

    void Choose(string folder)
    {
        destination = folder;
        ChosenText.Text = folder;
        ToolTipService.SetToolTip(ChosenText, folder);
        StartButton.IsEnabled = true;
        ErrorText.Visibility = Visibility.Collapsed;
    }

    void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        if (FolderDialog.Pick(windowHandle, multiple: false, "Choose the destination folder") is [var folder])
        {
            RecentList.ClearChoice();
            Choose(folder);
        }
    }

    void OnStartClick(object sender, RoutedEventArgs e)
    {
        if (destination is null) return;
        StartButton.IsEnabled = false;
        StartClicked?.Invoke(this, new StartJobRequest(Operation, Items, destination, Verify: VerifyBox.IsChecked == true,
            Conflict: Choices.SelectedConflict(ConflictBox)));
    }

    void OnCancelClick(object sender, RoutedEventArgs e) => Cancelled?.Invoke(this);
}
