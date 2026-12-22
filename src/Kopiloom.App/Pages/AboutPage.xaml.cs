using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Kopiloom.App.Pages;

public sealed partial class AboutPage : Page
{
    readonly bool loading = true;

    internal AboutPage(DashboardWindow window)
    {
        InitializeComponent();
        string png = Path.Combine(AppContext.BaseDirectory, "Assets", "Kopiloom.png");
        if (File.Exists(png)) Logo.Source = new BitmapImage(new Uri(png));
        VersionText.Text = "Version " + Updater.CurrentVersion;
        AutoToggle.IsOn = App.Settings.CheckForUpdates;
        loading = false;
        ShowUpdateState();
        Updater.Changed += ShowUpdateState;
        Unloaded += (_, _) => Updater.Changed -= ShowUpdateState;
    }

    void ShowUpdateState()
    {
        UpdateRing.IsActive = Updater.Status is UpdateStatus.Checking or UpdateStatus.Downloading;
        UpdateButton.IsEnabled = Updater.Status is not (UpdateStatus.Checking or UpdateStatus.Downloading or UpdateStatus.NotInstalled);
        UpdateButton.Content = Updater.Status == UpdateStatus.Available ? "Update and restart" : "Check for updates";
        AutoCard.IsEnabled = Updater.IsInstalled;
        UpdateCard.Description = Updater.Status switch
        {
            UpdateStatus.NotInstalled => "Automatic updates work only when Kopiloom was installed with its Setup program.",
            UpdateStatus.Checking => "Checking GitHub for a new version…",
            UpdateStatus.UpToDate => $"You have the latest version ({Updater.CurrentVersion}).",
            UpdateStatus.Available => $"Version {Updater.AvailableVersion} is available. Jobs and settings are kept, and running jobs carry on after the update.",
            UpdateStatus.Downloading => $"Downloading version {Updater.AvailableVersion}: {Updater.DownloadPercent}%. Kopiloom restarts when it is done.",
            UpdateStatus.Failed => "Could not check for updates. " + Updater.Error,
            _ => $"You have version {Updater.CurrentVersion}.",
        };
    }

    void OnUpdateClick(object sender, RoutedEventArgs e)
    {
        if (Updater.Status == UpdateStatus.Available) _ = App.UpdateNowAsync(XamlRoot);
        else _ = Updater.CheckAsync();
    }

    void OnAutoToggled(object sender, RoutedEventArgs e)
    {
        if (!loading) App.UpdateSettings(s => s.CheckForUpdates = AutoToggle.IsOn);
    }

    void OnLicenseClick(object sender, RoutedEventArgs e)
    {
        foreach (string file in new[] { "LICENSE.md", "THIRD-PARTY-NOTICES.txt" })
        {
            string path = Path.Combine(AppContext.BaseDirectory, file);
            if (!File.Exists(path)) continue;
            try { using var _ = Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { }
        }
    }
}
