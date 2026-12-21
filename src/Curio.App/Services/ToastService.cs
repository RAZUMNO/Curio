using Curio.App.ViewModels;

namespace Curio.App.Services;

/// <summary>
/// Shows toasts on the UI thread, one at a time in the order they were shown. The service owns no timing of its own: it only
/// raises <see cref="ToastShown"/> on the UI thread and the one <see cref="ToastHostViewModel"/> that shows them decides when a
/// plain toast hides (six seconds from the moment it is shown) and when one with actions stays.
/// </summary>
public sealed class ToastService : IToastService
{
    /// <summary>How long a toast without actions stays, counted from the moment it is shown.</summary>
    public static readonly TimeSpan PlainLifetime = TimeSpan.FromSeconds(6);

    private readonly IUiDispatcher _ui;

    /// <param name="ui">Posts to the UI thread (a notice can arrive on a worker thread).</param>
    public ToastService(IUiDispatcher ui)
    {
        ArgumentNullException.ThrowIfNull(ui);
        _ui = ui;
    }

    /// <summary>Raised on the UI thread when a toast is shown; the shell's host subscribes and shows it.</summary>
    public event Action<ToastMessage>? ToastShown;

    public void Show(ToastMessage toast)
    {
        ArgumentNullException.ThrowIfNull(toast);
        _ui.Post(() => ToastShown?.Invoke(toast));
    }
}
