using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Data.Library;
using Curio.Data.Maintenance;

namespace Curio.App.ViewModels;

/// <summary>The progress window of one files-root move: the bar, Cancel, and how it ended.</summary>
public sealed partial class MoveFilesRootViewModel : ObservableObject
{
    private readonly LibraryHost _host;
    private readonly string _target;
    private readonly MoveStarter _start;
    private readonly IUiDispatcher _ui;
    private readonly CancellationTokenSource _cancel = new();
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public MoveFilesRootViewModel(LibraryHost host, string target, MoveStarter start, IUiDispatcher ui)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(ui);
        _host = host;
        _target = target;
        _start = start;
        _ui = ui;
        IsRunning = true;
        CancelCommand = new RelayCommand(Cancel, () => IsRunning && !_cancel.IsCancellationRequested);
    }

    public string TargetText => string.Format(CultureInfo.CurrentCulture, Strings.MoveTarget, _target);

    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    public partial bool IsRunning { get; private set; }

    [ObservableProperty]
    public partial string? ResultText { get; private set; }

    /// <summary>Why nothing moves yet, or null.</summary>
    [ObservableProperty]
    public partial string? WaitingText { get; private set; }

    public IRelayCommand CancelCommand { get; }

    /// <summary>Completes when the move ended, however it ended.</summary>
    public Task Done => _done.Task;

    /// <summary>The window is to close (the library is closing).</summary>
    public event Action? CloseRequested;

    internal void RequestClose() => CloseRequested?.Invoke();

    /// <summary>The sentence for a move that failed with the exception message <paramref name="message"/>.</summary>
    public static string FailureText(string message) =>
        string.Format(CultureInfo.CurrentCulture, Strings.MoveFailed, MoveErrorText.For(message));

    public async Task RunAsync(CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cancel.Token);
        string text;
        // Before the start, which may wait at once.
        _host.Move.WaitingForExport += OnWaitingForExport;
        try
        {
            if (_start(_host, _target, new Percent(this), linked.Token) is not { } move)
            {
                text = Strings.MoveAlreadyRunning;
            }
            else
            {
                var result = await move;
                Progress = 1;
                text = result.Outcome == MoveOutcome.MovedCleanupPending ? ShellViewModel.MoveResumedText(result) : Strings.ToastMoveResumed;
            }
        }
        catch (OperationCanceledException)
        {
            var pending = await PendingAsync();
            text = pending ? Strings.MoveCancelledPending : Strings.MoveCancelled;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The files folder move did not finish: {e.Message}");
            text = FailureText(e.Message);
        }

        finally
        {
            _host.Move.WaitingForExport -= OnWaitingForExport;
        }

        WaitingText = null;
        ResultText = text;
        IsRunning = false;
        CancelCommand.NotifyCanExecuteChanged();
        _done.TrySetResult();
    }

    private void OnWaitingForExport(bool waiting) =>
        _ui.Post(() => WaitingText = waiting && IsRunning ? Strings.MoveWaitingForExport : null);

    // A read of the closed library fails; nobody looks at the text then.
    private async Task<bool> PendingAsync()
    {
        try
        {
            return await Task.Run(() => _host.Move.PendingTarget) is not null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The pending move could not be read: {e.Message}");
            return false;
        }
    }

    private void Cancel()
    {
        _cancel.Cancel();
        CancelCommand.NotifyCanExecuteChanged();
    }

    // The move reports for every block copied: only a new whole percent reaches the UI.
    private sealed class Percent(MoveFilesRootViewModel owner) : IProgress<double>
    {
        private int _last = -1;

        public void Report(double value)
        {
            var percent = (int)(value * 100);
            if (Interlocked.Exchange(ref _last, percent) != percent) owner._ui.Post(() => owner.Progress = Math.Max(owner.Progress, value));
        }
    }
}
