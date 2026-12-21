using Avalonia.Threading;

namespace Curio.App.Services;

/// <summary>
/// Runs what it is given on the UI thread. Host notices arrive on worker threads; every view-model that holds UI state posts
/// its changes through this, so no view-model ever touches a control from the thread a host called it on.
/// </summary>
public interface IUiDispatcher
{
    /// <summary>Queues <paramref name="action"/> on the UI thread (or runs it inline in the tests' implementation).</summary>
    void Post(Action action);
}

/// <summary>Posts to <see cref="Dispatcher.UIThread"/> with normal priority, so a burst of notices cannot starve input.</summary>
public sealed class AvaloniaUiDispatcher : IUiDispatcher
{
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
            return;
        }

        Dispatcher.UIThread.Post(action, DispatcherPriority.Normal);
    }
}

/// <summary>
/// What the app remembers between runs. <see cref="AppSettingsStore"/> is the file behind it; a test hands in one it controls.
/// </summary>
public interface IAppSettingsStore
{
    /// <summary>The stored settings, or the defaults when there is no file or it cannot be read.</summary>
    AppSettings Load();

    /// <summary>Writes <paramref name="settings"/> (atomically).</summary>
    void Save(AppSettings settings);
}

/// <summary>
/// Everything a library view-model needs from the shell, passed to its constructor: the dispatcher to post UI state changes,
/// the dialogs and toasts to ask and to tell, and the settings store that remembers the last library.
/// </summary>
public sealed record UiContext(IUiDispatcher Dispatcher, IDialogService Dialogs, IToastService Toasts, IAppSettingsStore AppSettings)
{
    /// <summary>
    /// The machine-specific services the app's hosts are built on. The app sets it once at start-up; a test that opens a real
    /// library hands its own platform to the page instead.
    /// </summary>
    public PlatformServices? Platform { get; init; }
}