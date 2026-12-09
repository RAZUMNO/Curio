using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using TagSystem.App.ViewModels;
using TagSystem.App.Views;

namespace TagSystem.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var options = StartupOptions.Parse(desktop.Args ?? []);
            desktop.MainWindow = new MainWindow
            {
                DataContext = new MainWindowViewModel(options.DemoItemCount),
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
