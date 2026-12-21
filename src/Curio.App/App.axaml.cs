using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;

namespace Curio.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var options = StartupOptions.Parse(desktop.Args ?? []);

            // The real services: the platform's pickers, toasts on the UI thread, and the settings file that remembers the
            // last library. The platform services the library host needs are built with it.
            var dialogs = new DialogService();
            var toasts = new ToastService(new AvaloniaUiDispatcher());
            var host = new ToastHostViewModel(toasts);
            var settings = new AppSettingsStore(AppSettingsStore.DefaultPath());
            var ui = new UiContext(new AvaloniaUiDispatcher(), dialogs, toasts, settings)
            {
                Platform = PlatformFactory.CreateDefault(),
            };

            var shell = new ShellViewModel(ui, new PlatformHostFactory(ui));
            var window = new MainWindow();
            window.Bind(shell, host);
            desktop.MainWindow = window;

            if (options.DemoItemCount > 0) shell.StartDemo(options.DemoItemCount);
            else _ = shell.StartAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }
}