using Microsoft.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Kopiloom.App;

static class Dialogs
{
    /// <summary>Asks before finished jobs are removed from the list.</summary>
    public static async Task<bool> ConfirmRemoveAsync(XamlRoot root, int count)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = count == 1 ? "Remove this job from the list?" : $"Remove {count:N0} finished jobs from the list?",
            Content = count == 1 ? "Only the record of the job will be removed; files are not touched."
                                 : "Only the record of the jobs will be removed; files are not touched.",
            PrimaryButtonText = "Remove",
            PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"],
            CloseButtonText = "Keep",
            DefaultButton = ContentDialogButton.Close,
        };
        MakeAccentRed(dialog);
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>Colors the dialog's accent button in the red used for errors, in every state of the button.</summary>
    static void MakeAccentRed(FrameworkElement scope)
    {
        var red = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        var white = new SolidColorBrush(Colors.White);
        foreach (string state in new[] { "", "PointerOver", "Pressed" })
        {
            scope.Resources["AccentButtonBackground" + state] = red;
            scope.Resources["AccentButtonForeground" + state] = white;
            scope.Resources["AccentButtonBorderBrush" + state] = red;
        }
    }
}
