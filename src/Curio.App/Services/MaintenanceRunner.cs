using System.Diagnostics;

namespace Curio.App.Services;

/// <summary>
/// One piece of start-up maintenance. <paramref name="Run"/> gets <see cref="MaintenanceRunner"/>'s wait-while-busy function
/// (a step that works in slices calls it between slices) and the runner's cancellation token. <paramref name="Writes"/>: the
/// step writes to the library's database or files, so a failed integrity check skips it.
/// </summary>
public sealed record MaintenanceStep(string Name, Func<Func<CancellationToken, Task>, CancellationToken, Task> Run, bool Writes);

/// <summary>
/// Thrown by a step (after it told the user) to say the library is damaged: the runner skips the steps that
/// <see cref="MaintenanceStep.Writes"/> from then on and carries on with the others.
/// </summary>
public sealed class MaintenanceWritesBlockedException() : Exception("The library failed its integrity check; the steps that write to it are skipped.");

/// <summary>
/// The delayed, low-priority work after the library opened (spec §8): <see cref="StartDelay"/> after <see cref="Start"/>, the
/// steps run one at a time, in order. Before each step, and between the slices of one that works in slices, the runner waits
/// (polling every <see cref="PollInterval"/>) while an import is active or a search streams: the user's work goes first. A step
/// that throws is traced and the next one runs. When they are done, <c>periodic</c> runs every <see cref="IdleDropInterval"/>
/// (the host drops the near-match index when idle), followed by the <c>repeated</c> step, on the terms of the others (the host's
/// daily backup). <see cref="DisposeAsync"/> cancels and waits for the running step.
/// </summary>
public sealed class MaintenanceRunner : IAsyncDisposable
{
    /// <summary>How long after <see cref="Start"/> the first step begins, so opening and the first paint are not slowed.</summary>
    public static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(5);

    /// <summary>How often the runner looks again while it must yield.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>How often the periodic action runs once the steps are done.</summary>
    public static readonly TimeSpan IdleDropInterval = TimeSpan.FromSeconds(60);

    private readonly IReadOnlyList<MaintenanceStep> _steps;
    private readonly Func<bool> _mustYield;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Action? _periodic;
    private readonly Action? _settled;
    private readonly MaintenanceStep? _repeated;
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _started;
    private int _searches;
    private int _busy;
    private Task _run = Task.CompletedTask;
    private Task _again = Task.CompletedTask;
    private volatile bool _writesBlocked;
    private Task? _disposing;

    /// <param name="steps">In the order they run.</param>
    /// <param name="mustYield">True while the user's own work runs (the host: an import job is active); searches are counted here.</param>
    /// <param name="delay">Waits (<see cref="Task.Delay(TimeSpan, CancellationToken)"/> in the app; tests control time).</param>
    /// <param name="periodic">Runs every <see cref="IdleDropInterval"/> after the steps; null for none.</param>
    /// <param name="settled">Runs once, right after the last step; null for none.</param>
    /// <param name="repeated">
    /// Runs every <see cref="IdleDropInterval"/> after the steps, as they do (yields, is skipped when it writes and the library
    /// failed its check) but without <see cref="IsBusy"/>: it mostly finds nothing to do. Null for none.
    /// </param>
    public MaintenanceRunner(IReadOnlyList<MaintenanceStep> steps, Func<bool> mustYield, Func<TimeSpan, CancellationToken, Task> delay, Action? periodic = null,
        Action? settled = null, MaintenanceStep? repeated = null)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(mustYield);
        ArgumentNullException.ThrowIfNull(delay);
        _steps = steps;
        _mustYield = mustYield;
        _delay = delay;
        _periodic = periodic;
        _settled = settled;
        _repeated = repeated;
    }

    /// <summary>True from the first step's start until the last one's end (not during the start delay).</summary>
    public bool IsBusy => Volatile.Read(ref _busy) != 0;

    /// <summary>Raised, on a worker thread, whenever <see cref="IsBusy"/> changes.</summary>
    public event Action? BusyChanged;

    /// <summary>The name of the step that runs the start-up check slices.</summary>
    public const string CheckStepName = "check";

    /// <summary>Raised, on a worker thread, when the start-up check step ended (also when it failed part way).</summary>
    public event Action? StartupChecksFinished;

    /// <summary>Completes when the steps are done (or the runner was disposed). The periodic action goes on after.</summary>
    internal Task WhenFinishedAsync => _finished.Task;

    internal IReadOnlyList<string> StepNames => [.. _steps.Select(s => s.Name)];

    /// <summary>Starts the delay and then the steps; the first call only. After <see cref="DisposeAsync"/> it does nothing.</summary>
    public void Start()
    {
        // Under the lock DisposeAsync takes to begin disposing: the source is not disposed while its token is read, and a start
        // that comes after the dispose began never creates a task nobody waits for.
        lock (_cts)
        {
            if (_disposing is not null || Interlocked.Exchange(ref _started, 1) != 0) return;
            var token = _cts.Token;
            _run = Task.Run(() => RunAsync(token));
        }
    }

    /// <summary>A search began streaming ids: the steps wait until it ends. Calls nest.</summary>
    public void SearchStarted() => Interlocked.Increment(ref _searches);

    /// <summary>The search that called <see cref="SearchStarted"/> ended (also cancelled or failed).</summary>
    public void SearchEnded() => Interlocked.Decrement(ref _searches);

    /// <summary>Test seam: searches that started and have not ended.</summary>
    internal int ActiveSearches => Volatile.Read(ref _searches);

    /// <summary>
    /// Runs the named steps once more, in their order, after the first pass (and after an earlier call's): for the work a
    /// pass skipped because the files folder was not there.
    /// </summary>
    public void RunAgain(IReadOnlyCollection<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        lock (_cts)
        {
            if (_disposing is not null) return;
            var token = _cts.Token;
            var previous = _again;
            _again = Task.Run(() => RunAgainAsync(previous, names, token));
        }
    }

    /// <summary>Completes when the steps asked for again are done.</summary>
    internal Task WhenRunAgainFinishedAsync
    {
        get
        {
            lock (_cts) return _again;
        }
    }

    private async Task RunAgainAsync(Task previous, IReadOnlyCollection<string> names, CancellationToken ct)
    {
        try
        {
            await previous.ConfigureAwait(false);
            await _finished.Task.WaitAsync(ct).ConfigureAwait(false);
            await RunStepsAsync(_steps.Where(s => names.Contains(s.Name)), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // disposed
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_cts) _disposing ??= DisposeCoreAsync();
        return new ValueTask(_disposing);
    }

    private async Task DisposeCoreAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        try
        {
            await _run.ConfigureAwait(false);
            await _again.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Ended by the cancellation.
        }

        _finished.TrySetResult();
        _cts.Dispose();
    }

    private bool ShouldYield() => _mustYield() || Volatile.Read(ref _searches) > 0;

    /// <summary>Waits while an import is active or a search streams; also for work beside the steps.</summary>
    internal async Task WaitWhileBusyAsync(CancellationToken ct)
    {
        while (ShouldYield()) await _delay(PollInterval, ct).ConfigureAwait(false);
    }

    /// <summary>Waits while a search streams only: for work the user asked for and watches, which an import must not hold up.</summary>
    internal async Task WaitWhileSearchingAsync(CancellationToken ct)
    {
        while (ActiveSearches > 0) await _delay(PollInterval, ct).ConfigureAwait(false);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await _delay(StartDelay, ct).ConfigureAwait(false);
            await RunStepsAsync(_steps, ct).ConfigureAwait(false);
            try
            {
                _settled?.Invoke();
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            {
                Trace.TraceWarning($"Maintenance: the action after the steps failed: {e.Message}");
            }

            _finished.TrySetResult();
            if (_periodic is null && _repeated is null) return;
            while (true)
            {
                await _delay(IdleDropInterval, ct).ConfigureAwait(false);
                try
                {
                    _periodic?.Invoke();
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Trace.TraceWarning($"Maintenance: the periodic action failed: {e.Message}");
                }

                if (_repeated is not null && !(_writesBlocked && _repeated.Writes)) await RunStepAsync(_repeated, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Disposed: whatever ran stopped at its next check.
        }
        finally
        {
            SetBusy(false);
            _finished.TrySetResult();
        }
    }

    private async Task RunStepsAsync(IEnumerable<MaintenanceStep> steps, CancellationToken ct)
    {
        SetBusy(true);
        try
        {
            foreach (var step in steps)
            {
                if (!await RunStepAsync(step, ct).ConfigureAwait(false)) continue;

                if (step.Name == CheckStepName) Raise(StartupChecksFinished, nameof(StartupChecksFinished));
            }
        }
        finally
        {
            SetBusy(false);
        }
    }

    // False when the step was skipped.
    private async Task<bool> RunStepAsync(MaintenanceStep step, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_writesBlocked && step.Writes)
        {
            Trace.TraceWarning($"Maintenance: '{step.Name}' is skipped, the library failed its integrity check.");
            return false;
        }

        await WaitWhileBusyAsync(ct).ConfigureAwait(false);
        try
        {
            await step.Run(WaitWhileBusyAsync, ct).ConfigureAwait(false);
        }
        catch (MaintenanceWritesBlockedException)
        {
            _writesBlocked = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Maintenance: '{step.Name}' failed, the next step runs: {e}");
        }

        return true;
    }

    private void SetBusy(bool busy)
    {
        if (Interlocked.Exchange(ref _busy, busy ? 1 : 0) == (busy ? 1 : 0)) return;
        Raise(BusyChanged, nameof(BusyChanged));
    }

    // A handler's failure never stops the steps.
    private static void Raise(Action? handlers, string name)
    {
        try
        {
            handlers?.Invoke();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Maintenance: a {name} handler failed: {e.Message}");
        }
    }
}
