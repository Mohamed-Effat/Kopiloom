using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Kopiloom.App.Controls;

/// <summary>Recent destination folders, each shown as its name with the full path in small text below.</summary>
public sealed partial class RecentFolderList : ListView
{
    public RecentFolderList()
    {
        SelectionMode = ListViewSelectionMode.Single;
        BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(4);
        Padding = new Thickness(0, 2, 0, 2);
        SelectionChanged += (_, _) => { if (SelectedItem is ListViewItem { Tag: string folder }) Chosen?.Invoke(folder); };
    }

    /// <summary>Raised when the user picks a folder from the list.</summary>
    public event Action<string>? Chosen;

    /// <summary>Shows the folders that still exist; the list hides itself when none do.</summary>
    public void Show(IEnumerable<string> folders)
    {
        Items.Clear();
        foreach (string folder in folders.Where(Directory.Exists)) Items.Add(Row(folder));
        Visibility = Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ClearChoice() => SelectedItem = null;

    static ListViewItem Row(string folder)
    {
        var name = new TextBlock { Text = Format.Leaf(folder), TextTrimming = TextTrimming.CharacterEllipsis };
        var path = new TextBlock
        {
            Text = folder,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var item = new ListViewItem { Content = new StackPanel { Children = { name, path } }, Tag = folder, Padding = new Thickness(10, 4, 10, 4) };
        AutomationProperties.SetName(item, folder);
        ToolTipService.SetToolTip(item, folder);
        return item;
    }
}
