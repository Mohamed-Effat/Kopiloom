using CommunityToolkit.WinUI.Controls;
using Kopiloom.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kopiloom.App.Pages;

public sealed partial class SettingsPage : Page
{
    static readonly int[] WorkerChoices = [1, 2, 4, 8, 16, 32, 64];

    bool loading = true;

    internal SettingsPage(DashboardWindow window)
    {
        InitializeComponent();
        var s = App.Settings;

        foreach (var card in EntryCards)
        {
            var entry = (MenuEntry)Enum.Parse(typeof(MenuEntry), (string)card.Tag);
            card.Header = ExplorerMenu.Label(entry);
            card.Description = ExplorerMenu.Description(entry);
            ((ToggleSwitch)card.Content).IsOn = !s.HiddenMenuEntries.Contains(entry);
        }
        MenuToggle.IsOn = s.ExplorerMenu;
        UpdateEntryCards();

        AutostartToggle.IsOn = AgentProcess.AutostartEnabled;
        DesktopToggle.IsOn = File.Exists(Shortcuts.DesktopPath);
        StartMenuToggle.IsOn = File.Exists(Shortcuts.StartMenuPath);
        if (!Updater.IsInstalled)
        {
            DesktopCard.IsEnabled = StartMenuCard.IsEnabled = false;
            DesktopCard.Description = StartMenuCard.Description = "Only for a copy installed with Setup.";
        }
        Select(AfterRestartBox, s.AfterRestart.ToString());
        AwakeToggle.IsOn = s.KeepAwake;
        WorkersBox.Items.Add(new ComboBoxItem { Content = "Automatic", Tag = 0 });
        foreach (int n in WorkerChoices) WorkersBox.Items.Add(new ComboBoxItem { Content = n.ToString(), Tag = n });
        WorkersBox.SelectedIndex = s.DefaultWorkers is { } w && Array.IndexOf(WorkerChoices, w) is >= 0 and var i ? i + 1 : 0;
        Choices.FillConflicts(ConflictBox, s.DefaultConflict);
        VerifyToggle.IsOn = s.VerifyByDefault;
        CloseToggle.IsOn = s.CloseWhenDone;
        Select(ThemeBox, s.Theme.ToString());
        loading = false;
        CheckMenu();
    }

    SettingsCard[] EntryCards => [CopyToCard, MoveToCard, CopyCard, CutCard, PasteCard];

    static void Select(ComboBox box, string tag) =>
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag) ?? box.Items[0];

    static string? SelectedTag(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string;

    // ---- Explorer menu ----

    void UpdateEntryCards()
    {
        foreach (var card in EntryCards) card.IsEnabled = MenuToggle.IsOn;
    }

    void OnMenuToggled(object sender, RoutedEventArgs e)
    {
        UpdateEntryCards();
        if (loading) return;
        App.UpdateSettings(s => s.ExplorerMenu = MenuToggle.IsOn);
        ApplyMenu();
    }

    void OnEntryToggled(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        var toggle = (ToggleSwitch)sender;
        var card = EntryCards.First(c => ReferenceEquals(c.Content, toggle));
        var entry = (MenuEntry)Enum.Parse(typeof(MenuEntry), (string)card.Tag);
        App.UpdateSettings(s =>
        {
            s.HiddenMenuEntries.Remove(entry);
            if (!toggle.IsOn) s.HiddenMenuEntries.Add(entry);
        });
        ApplyMenu();
    }

    void OnMenuSetupClick(object sender, RoutedEventArgs e) => ApplyMenu();

    void ApplyMenu()
    {
        try
        {
            if (!File.Exists(AgentProcess.ExePath))
                throw new FileNotFoundException($"{AgentProcess.ExePath} was not found, so the menu entries would not work.");
            ExplorerMenu.Apply(App.Settings, AgentProcess.ExePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            ShowMenuProblem($"Could not change the menu entries: {ex.Message}", canFix: false);
            return;
        }
        CheckMenu();
    }

    /// <summary>Says so when the registry does not hold what the settings ask for, such as for a copy of Kopiloom that
    /// was not installed with Setup, or one installed in another folder.</summary>
    void CheckMenu()
    {
        if (ExplorerMenu.Matches(App.Settings, AgentProcess.ExePath))
        {
            MenuBar.IsOpen = false;
            MenuBar.Visibility = Visibility.Collapsed;
        }
        else ShowMenuProblem("The menu entries are not set up for this copy of Kopiloom.", canFix: true);
    }

    void ShowMenuProblem(string message, bool canFix)
    {
        MenuBar.Message = message;
        ((Button)MenuBar.ActionButton).Visibility = canFix ? Visibility.Visible : Visibility.Collapsed;
        MenuBar.IsOpen = true;
        MenuBar.Visibility = Visibility.Visible;
    }

    // ---- The rest ----

    void OnShortcutToggled(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        bool desktop = DesktopToggle.IsOn, startMenu = StartMenuToggle.IsOn;
        App.UpdateSettings(s =>
        {
            s.DesktopShortcut = desktop;
            s.StartMenuShortcut = startMenu;
        });
        Shortcuts.Apply(App.Settings);
    }

    void OnAutostartToggled(object sender, RoutedEventArgs e)
    {
        if (!loading) AgentProcess.SetAutostart(AutostartToggle.IsOn);
    }

    void OnAfterRestartChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!loading && Enum.TryParse<AfterRestart>(SelectedTag(AfterRestartBox), out var v)) App.UpdateSettings(s => s.AfterRestart = v);
    }

    void OnAwakeToggled(object sender, RoutedEventArgs e)
    {
        if (!loading) App.UpdateSettings(s => s.KeepAwake = AwakeToggle.IsOn);
    }

    void OnWorkersChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!loading && WorkersBox.SelectedItem is ComboBoxItem { Tag: int n }) App.UpdateSettings(s => s.DefaultWorkers = n > 0 ? n : null);
    }

    void OnConflictChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        var choice = Choices.SelectedConflict(ConflictBox);
        App.UpdateSettings(s => s.DefaultConflict = choice);
    }

    void OnVerifyToggled(object sender, RoutedEventArgs e)
    {
        if (!loading) App.UpdateSettings(s => s.VerifyByDefault = VerifyToggle.IsOn);
    }

    void OnCloseToggled(object sender, RoutedEventArgs e)
    {
        if (!loading) App.UpdateSettings(s => s.CloseWhenDone = CloseToggle.IsOn);
    }

    void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || !Enum.TryParse<AppTheme>(SelectedTag(ThemeBox), out var v)) return;
        App.UpdateSettings(s => s.Theme = v);
        App.NotifyThemeChanged();
    }
}
