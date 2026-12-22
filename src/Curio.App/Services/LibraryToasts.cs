namespace Curio.App.Services;

/// <summary>
/// The toasts of one open library. <see cref="Close"/> (the library is closing) takes every one of them away, so that no
/// report, offer or failure of it stays over the start page or the next library, and drops what comes later. Any thread.
/// </summary>
public sealed class LibraryToasts(IToastService inner) : IToastService, IToastTracker
{
    private readonly List<ToastMessage> _shown = [];
    private readonly object _lock = new();
    private bool _closed;

    public void Show(ToastMessage toast)
    {
        ArgumentNullException.ThrowIfNull(toast);
        lock (_lock)
        {
            if (_closed) return;
            if (inner is IToastTracker tracker) _shown.RemoveAll(t => !tracker.IsPending(t));
            _shown.Add(toast);
            inner.Show(toast);   // under the lock: a close cannot slip in between
        }
    }

    public bool IsPending(ToastMessage toast) => inner is not IToastTracker tracker || tracker.IsPending(toast);

    public void Withdraw(ToastMessage toast) => (inner as IToastTracker)?.Withdraw(toast);

    public void Close()
    {
        ToastMessage[] shown;
        lock (_lock)
        {
            _closed = true;
            shown = [.. _shown];
            _shown.Clear();
        }

        // Newest first, so that taking the one on screen away does not bring another of them up for a moment.
        for (var i = shown.Length - 1; i >= 0; i--) Withdraw(shown[i]);
    }
}
