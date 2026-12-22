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
            var args = desktop.Args ?? [];
            var options = StartupOptions.Parse(args);
            var demoItems = options.DemoItemCount > 0 ? options.DemoItemCount
                : args.Contains("--demo-items", StringComparer.Ordinal) ? 0
                : (int?)null;

            var dispatcher = AvaloniaUiDispatcher.Instance;
            var platform = PlatformFactory.CreateDefault();
            var settings = new AppSettingsStore(AppSettingsStore.DefaultPath());
            var toasts = new ToastService(dispatcher);
            MainWindow? window = null;
            var dialogs = new DialogService(() => window, toasts);
            var shell = new ShellViewModel(dispatcher, dialogs, settings, platform, toasts, demoItems,
                new AvaloniaClipboardFiles(() => window), new AvaloniaClipboardText(() => window),
                new DispatcherPlaybackClock());
            window = new MainWindow { DataContext = shell };
            desktop.MainWindow = window;
            window.Opened += (_, _) => _ = shell.StartAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
