using System.Collections.Concurrent;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Services;

namespace Curio.App.ViewModels;

/// <summary>
/// One toast at a time, bottom-right, in the order they were shown. A toast without actions hides after six seconds; one with
/// actions stays until it is acted on or closed. Showing a toast never takes the keyboard focus.
/// </summary>
public sealed partial class ToastHostViewModel : ObservableObject
{
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly ConcurrentQueue<ToastMessage> _queue = new();
    private CancellationTokenSource? _timer;
    private Task? _arm;

    [ObservableProperty]
    private ToastMessage? _current;

    [ObservableProperty]
    private bool _visible;

    /// <summary>
    /// A second toast replaces the first one, so every bound member has to notify: with only <see cref="HasToast"/> raised the
    /// new toast would show the previous one's text and buttons.
    /// </summary>
    partial void OnCurrentChanged(ToastMessage? value)
    {
        OnPropertyChanged(nameof(HasToast));
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(Actions));
        OnPropertyChanged(nameof(HasActions));
    }

    public ToastHostViewModel(IToastService toasts)
        : this(toasts, (span, ct) => Task.Delay(span, ct))
    {
    }

    /// <param name="toasts">Told when the user closes a toast, so the next one can show.</param>
    /// <param name="delay">Waits before hiding a plain toast; the tests control time.</param>
    public ToastHostViewModel(IToastService toasts, Func<TimeSpan, CancellationToken, Task> delay)
    {
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(delay);
        _delay = delay;
        RunActionCommand = new AsyncRelayCommand<ToastAction?>(RunAsync);
        DismissCommand = new RelayCommand(Dismiss);
        toasts.ToastShown += Enqueue;
    }

    /// <summary>Everything waiting behind <see cref="Current"/>, in order.</summary>
    public IReadOnlyList<ToastMessage> Toasts => [.. _queue];

    /// <summary>True while a toast is showing.</summary>
    public bool HasToast => Current is not null;

    /// <summary>The sentence the showing toast carries.</summary>
    public string Text => Current?.Text ?? "";

    /// <summary>What the showing toast offers; empty for a plain toast.</summary>
    public IReadOnlyList<ToastAction> Actions => Current?.Actions ?? [];

    /// <summary>True while the showing toast has buttons.</summary>
    public bool HasActions => Actions.Count > 0;

    /// <summary>The close button: hides the showing toast and shows the next one.</summary>
    public IRelayCommand DismissCommand { get; }

    /// <summary>Runs one of the showing toast's actions.</summary>
    public IAsyncRelayCommand<ToastAction> RunActionCommand { get; }

    /// <summary>Queues <paramref name="toast"/> and shows it when nothing else is up. The tests call this directly; the app
    /// never does — toasts reach the host through <see cref="IToastService.Show"/>, and a toast shown twice would show twice.</summary>
    public Task Show(ToastMessage toast)
    {
        ArgumentNullException.ThrowIfNull(toast);
        _queue.Enqueue(toast);
        return ShowNextAsync();
    }

    /// <summary>Hides <see cref="Current"/> and shows the next one.</summary>
    public void Hide()
    {
        _timer?.Cancel();
        Current = null;
        Visible = false;
        _arm = ShowNextAsync();
    }

    /// <summary>The dismiss button: hides and tells the service, so the next toast shows.</summary>
    public void Dismiss()
    {
        Hide();
    }

    /// <summary>Runs the toast's action and hides it.</summary>
    public Task RunAsync(ToastAction? action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Hide();
        return action.Run();
    }

    /// <summary>Runs until every toast's hiding timer has finished; the tests await it.</summary>
    public Task Idle => _arm ?? Task.CompletedTask;

    private void Enqueue(ToastMessage toast)
    {
        _queue.Enqueue(toast);
        _arm = ShowNextAsync();
    }

    private async Task ShowNextAsync()
    {
        if (Current is not null || _queue.IsEmpty) return;
        if (!_queue.TryDequeue(out var toast)) return;
        Current = toast;
        Visible = true;
        if (toast.Actions.Count > 0) return;   // it stays until it is acted on or closed: no timer at all

        _timer?.Cancel();
        var timer = new CancellationTokenSource();
        _timer = timer;
        _arm = ArmAsync(toast, timer);
        await _arm;
    }

    private async Task ArmAsync(ToastMessage toast, CancellationTokenSource timer)
    {
        try
        {
            await _delay(ToastService.PlainLifetime, timer.Token);
            if (Current == toast) Hide();
        }
        catch (OperationCanceledException)
        {
            // The user closed it, or another toast replaced it.
        }
        finally
        {
            timer.Dispose();
        }
    }
}