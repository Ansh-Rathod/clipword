using Microsoft.UI.Xaml;

namespace Clipword;

public partial class App : Application
{
    private AppHost? _host;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Core.Log.Error("crash.ui", "unhandled UI exception", e.Exception);
            Core.Log.Flush();
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _host = new AppHost();
        _host.Start();
    }
}
