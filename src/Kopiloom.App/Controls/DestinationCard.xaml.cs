using Kopiloom.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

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
        foreach (string folder in recent.Where(Directory.Exists))
            RecentList.Items.Add(RecentItem(folder));
        RecentList.Visibility = RecentList.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The folder's name, with its full path in small text below.</summary>
    static ListViewItem RecentItem(string folder)
    {
        var name = new TextBlock { Text = Format.Leaf(folder), TextTrimming = TextTrimming.CharacterEllipsis };
        var path = new TextBlock
        {
            Text = folder,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var item = new ListViewItem { Content = new StackPanel { Children = { name, path } }, Tag = folder, Padding = new Thickness(10, 4, 10, 4) };
        AutomationProperties.SetName(item, folder);
        ToolTipService.SetToolTip(item, folder);
        return item;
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

    void OnRecentSelected(object sender, SelectionChangedEventArgs e)
    {
        if (RecentList.SelectedItem is ListViewItem { Tag: string folder }) Choose(folder);
    }

    async void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, windowHandle);
        if (await picker.PickSingleFolderAsync() is { } folder)
        {
            RecentList.SelectedItem = null;
            Choose(folder.Path);
        }
    }

    void OnStartClick(object sender, RoutedEventArgs e)
    {
        if (destination is null) return;
        StartButton.IsEnabled = false;
        var conflict = ConflictBox.SelectedIndex switch
        {
            1 => JobConflict.Skip,
            2 => JobConflict.Overwrite,
            3 => JobConflict.OverwriteIfOlder,
            4 => JobConflict.KeepBoth,
            _ => JobConflict.Ask,
        };
        StartClicked?.Invoke(this, new StartJobRequest(Operation, Items, destination, Verify: VerifyBox.IsChecked == true, Conflict: conflict));
    }

    void OnCancelClick(object sender, RoutedEventArgs e) => Cancelled?.Invoke(this);
}
