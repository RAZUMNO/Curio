using Avalonia.Controls;
using Curio.Core.Time;
using Curio.Online.Updates;

namespace Curio.App.Services;

/// <summary>What the app does with the updates, apart from <see cref="App"/> so that it can be tested.</summary>
internal sealed class AppUpdates(IAppUpdater updater, AppSettingsStore settings, IClock clock, IUiDispatcher ui,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    public UpdateService Service { get; } = new(updater, settings, clock, ui, delay);

    /// <summary>A demo grid is for measuring, so it never looks and never installs.</summary>
    // Never disposed: once it started the update program, it holds the package until the process ends.
    public static IAppUpdater UpdaterFor(bool demo) => demo
        ? new NoUpdater()
        : new VelopackUpdater(new ReleaseFeed(ReleaseFeed.NewHandler(), AppVersion.Current, ReleaseKeys.All), ReleaseKeys.All);

    /// <summary>The looks begin once the window shows; <see cref="UpdateService.Start"/> takes only the first call.</summary>
    public void StartWhenShown(Window window) => window.Opened += (_, _) => Service.Start();

    /// <summary>
    /// Cancels a look and waits for the settings being written, also those of an install that was just given up. Not for
    /// longer than two seconds: an install that hangs does not hold up the exit.
    /// </summary>
    public void Exit() => Service.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
}
