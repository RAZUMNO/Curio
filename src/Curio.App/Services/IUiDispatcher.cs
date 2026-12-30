using Avalonia.Threading;
using Curio.App.Themes;

namespace Curio.App.Services;

/// <summary>The UI thread's queue. Host events arrive on worker threads and are posted through this.</summary>
public interface IUiDispatcher
{
    void Post(Action action);

    /// <summary>Behind what is drawn and typed: for work done in steps.</summary>
    void PostBackground(Action action) => Post(action);
}

/// <summary>Posts to Avalonia's UI thread (<see cref="Dispatcher.UIThread"/>).</summary>
public sealed class AvaloniaUiDispatcher : IUiDispatcher
{
    public static readonly AvaloniaUiDispatcher Instance = new();

    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Dispatcher.UIThread.Post(action);
    }

    public void PostBackground(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Dispatcher.UIThread.Post(action, DispatcherPriority.Background);
    }
}

/// <summary>
/// What every library view-model needs from the shell: the dispatcher, the dialogs, the toasts, the app settings and the theme.
/// Built once by <c>ShellViewModel</c> and handed to the pages.
/// </summary>
public sealed record UiContext(IUiDispatcher Dispatcher, IDialogService Dialogs, IToastService Toasts, AppSettingsStore AppSettings)
{
    public ThemeService Themes { get; init; } = App.Themes;

    public IWebPages Pages { get; init; } = NoWebPages.Instance;

    /// <summary>The updates as Settings shows them; null where there are none to show.</summary>
    public ViewModels.UpdatesViewModel? Updates { get; init; }

    /// <summary>"More" under a file's facts is open: kept while the app runs.</summary>
    public bool IsMoreOpen { get; set; }

    public IClipboardFiles Clipboard { get; init; } = NoClipboardFiles.Instance;

    public IClipboardText ClipboardText { get; init; } = NoClipboardText.Instance;

    /// <summary>The time the grid plays on; the app gives a ticking one, so nothing plays unless asked for.</summary>
    public IPlaybackClock Playback { get; init; } = StoppedPlaybackClock.Instance;

    /// <summary>How a view-model waits (tests end it by hand).</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;
}
