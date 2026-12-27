using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Curio.App.Services;
using Curio.App.Controls;
using Curio.App.Themes;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Online.Updates;

namespace Curio.App;

public partial class App : Application
{
    /// <summary>The theme that shows. Set by <see cref="Initialize"/>, so that tests and tools have one too.</summary>
    public static ThemeService Themes { get; private set; } = null!;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        ListKeyFocus.Register();
        Themes = new ThemeService(this, store: null);
        Themes.Apply(ThemeList.Default.Key, ThemeMode.System);
    }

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
            // Before the first window, so that it never shows in another theme or mode.
            Themes = new ThemeService(this, settings);
            Themes.ApplyStored();
            var toasts = new ToastService(dispatcher);
            MainWindow? window = null;
            var dialogs = new DialogService(() => window, toasts);
            // Never disposed: once it started the update program, it holds the package until the process ends.
            IAppUpdater updater = demoItems is null
                ? new VelopackUpdater(new ReleaseFeed(ReleaseFeed.NewHandler(), AppVersion.Current, ReleaseKeys.All), ReleaseKeys.All)
                : new NoUpdater();
            var updates = new UpdateService(updater, settings, platform.Clock, dispatcher);
            var shell = new ShellViewModel(dispatcher, dialogs, settings, platform, toasts, demoItems,
                new AvaloniaClipboardFiles(() => window), new AvaloniaClipboardText(() => window),
                new DispatcherPlaybackClock(), updates);
            window = new MainWindow { DataContext = shell };
            desktop.MainWindow = window;
            window.Opened += (_, _) =>
            {
                updates.Start();
                _ = shell.StartAsync();
            };
            // Cancels a look and waits for the settings being written.
            desktop.Exit += (_, _) => updates.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
            // A theme picked just before closing is still written.
            desktop.Exit += (_, _) => Themes.Written.Wait(TimeSpan.FromSeconds(2));
        }

        base.OnFrameworkInitializationCompleted();
    }
}
