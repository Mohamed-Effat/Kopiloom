using Microsoft.UI.Xaml;

namespace Kopiloom.App;

public partial class App : Application
{
    Window? window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        window = new MainWindow();
        window.Activate();
    }
}
