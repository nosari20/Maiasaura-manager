using Microsoft.UI.Xaml;

namespace MaiaManager;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        Language.Load();
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();
    }

    /// <summary>Opens the window again in the new language, keeping the work in progress.</summary>
    public void Replace(MainWindow old)
    {
        _window = new MainWindow(old);
        _window.Activate();
        old.Close();
    }
}
