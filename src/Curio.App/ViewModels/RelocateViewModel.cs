using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Data.Maintenance;

namespace Curio.App.ViewModels;

/// <summary>Starts a relocation; null when another operation on the files folder runs. The shell's tracks it.</summary>
public delegate Task<RelocateReport>? RelocateStarter(string target, bool verifyAll, IProgress<double> progress, CancellationToken ct);

/// <summary>
/// The "Locate folder" window: the folder picked, whether to check every file's contents, the progress, Cancel, and what
/// was found. A refusal can be followed by another try (after fixing the folder).
/// </summary>
public sealed partial class RelocateViewModel : ObservableObject
{
    private readonly string _target;
    private readonly RelocateStarter _start;
    private readonly Func<bool> _available;
    private readonly IUiDispatcher _ui;
    private CancellationTokenSource? _cancel;

    public RelocateViewModel(string target, RelocateStarter start, Func<bool> available, IUiDispatcher ui)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(available);
        ArgumentNullException.ThrowIfNull(ui);
        _target = target;
        _start = start;
        _available = available;
        _ui = ui;
        StartCommand = new AsyncRelayCommand(RunAsync, () => !IsRunning && !IsSwitched);
        CancelCommand = new RelayCommand(Cancel, () => _cancel is { IsCancellationRequested: false });
    }

    public string IntroText => string.Format(CultureInfo.CurrentCulture, Strings.RelocateIntro, _target);

    [ObservableProperty]
    public partial bool VerifyAll { get; set; }

    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChoose))]
    public partial bool IsRunning { get; private set; }

    /// <summary>The library uses the folder now: only Close is left.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChoose))]
    public partial bool IsSwitched { get; private set; }

    public bool CanChoose => !IsRunning && !IsSwitched;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    public partial string? ResultText { get; private set; }

    public bool HasResult => ResultText is not null;

    public IAsyncRelayCommand StartCommand { get; }

    public IRelayCommand CancelCommand { get; }

    /// <summary>The window is to close (the library is closing).</summary>
    public event Action? CloseRequested;

    internal void RequestClose()
    {
        Cancel();
        CloseRequested?.Invoke();
    }

    private async Task RunAsync()
    {
        if (IsRunning || IsSwitched) return;
        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        IsRunning = true;
        ResultText = null;
        Progress = 0;
        NotifyCommands();
        var switched = false;
        string text;
        try
        {
            if (_start(_target, VerifyAll, new Percent(this), cancel.Token) is not { } run)
            {
                text = Strings.RelocateBusy;
            }
            else
            {
                var report = await run;
                switched = report.Result == RelocateResult.Switched;
                text = Describe(report);
            }
        }
        catch (OperationCanceledException)
        {
            text = Strings.RelocateCancelled;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The files folder could not be located: {e}");
            text = string.Format(CultureInfo.CurrentCulture, Strings.RelocateFailed, e.Message);
        }

        _cancel = null;
        IsSwitched = switched;
        IsRunning = false;
        ResultText = text;
        NotifyCommands();
    }

    private string Describe(RelocateReport report)
    {
        var culture = CultureInfo.CurrentCulture;
        var wrong = report.Missing + report.Mismatched;
        return report.Result switch
        {
            RelocateResult.Switched => _available() ? Strings.RelocateSwitched : Strings.RelocateSwitchedUnavailable,
            RelocateResult.NotThisLibrary when report.OtherLibrary => Strings.RelocateOtherLibrary,
            RelocateResult.NotThisLibrary => report.Mismatched switch
            {
                0 => Strings.RelocateNotThisLibrary,
                1 => Strings.RelocateOtherFileOne,
                var n => string.Format(culture, Strings.RelocateOtherFiles, n),
            },
            RelocateResult.MissingFiles => string.Format(culture, wrong == 1 ? Strings.RelocateMissingOne : Strings.RelocateMissing, wrong, report.Checked),
            RelocateResult.MovePending => Strings.RelocateMovePending,
            _ => Strings.RelocateUnreachable,
        };
    }

    private void Cancel()
    {
        _cancel?.Cancel();
        CancelCommand.NotifyCanExecuteChanged();
    }

    private void NotifyCommands()
    {
        StartCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
    }

    // The check reports for every file: only a new whole percent reaches the UI.
    private sealed class Percent(RelocateViewModel owner) : IProgress<double>
    {
        private int _last = -1;

        public void Report(double value)
        {
            var percent = (int)(value * 100);
            if (Interlocked.Exchange(ref _last, percent) != percent) owner._ui.Post(() => owner.Progress = Math.Max(owner.Progress, value));
        }
    }
}
