using System.Diagnostics;
using Curio.Core.Time;
using Curio.Core.Updates;
using Curio.Online.Updates;

namespace Curio.App.Services;

public enum UpdatePhase { NotInstalled, Idle, Checking, Downloading, Ready, Failed }

/// <summary>
/// What Curio says about updates. <see cref="Version"/> is the one being downloaded, ready or not installed; while idle,
/// a newer one that was seen and not downloaded.
/// </summary>
public sealed record UpdateState(UpdatePhase Phase, Version? Version = null, int Percent = 0, UpdateProblem? Problem = null);

/// <summary>What a view shows of <see cref="UpdateService"/>, all of one moment.</summary>
/// <param name="TestsByVersion">Nobody chose, and test versions come because the running version is one.</param>
internal sealed record UpdateSnapshot(
    UpdateState State, ReadyUpdate? Ready, int FinishedLooks, long? LastLook, bool Automatic, bool Tests,
    bool TestsByVersion);

/// <summary>
/// When Curio looks for a new version, what it knows about one, and what closing does with it (MU spec §7). There is one
/// look at a time and a second request joins it. The calls of the updater that touch files are made one after the other,
/// behind one gate. From the UI thread.
/// </summary>
public sealed class UpdateService : IAsyncDisposable
{
    private static readonly TimeSpan FirstLook = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BetweenChecks = TimeSpan.FromHours(1);
    private static readonly TimeSpan BetweenUpdateRuns = TimeSpan.FromMilliseconds(500);

    private readonly IAppUpdater _updater;
    private readonly UpdateSettings _settings;
    private readonly IClock _clock;
    private readonly IUiDispatcher _ui;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    // Around ReadyAsync, DownloadAsync, DiscardAsync and InstallAsync.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _closing = new();   // never disposed: a late task still reads it

    // All of the below under _lock.
    private UpdateState _rest;        // what is said while nothing looks
    private UpdateState? _busy;       // what is said while a look runs
    private ReadyUpdate? _ready;
    private bool _released;           // _ready is known to be no test version; a download from an earlier run is not
    private bool _known;              // whether _ready says what is on disk
    private bool _retry;              // the last look failed, and an hour may change that
    private long? _lasting;           // when one failed for a reason that an hour does not change

    private Task _look = Task.CompletedTask;
    private CancellationTokenSource? _lookCancel;   // set while a look runs
    private bool _byHand;                           // somebody waits to hear how the running look ends
    private bool _again;                            // a switch changed what it should have asked
    private bool _withdraw;                         // test versions were switched off: ask even with updates off
    private int _finishedLooks;
    private Task<UpdateProblem?>? _install;
    private Task _loop = Task.CompletedTask;
    private bool _installing;                       // stays true once the update program was started
    private bool _started;
    private bool _disposed;

    public UpdateService(IAppUpdater updater, AppSettingsStore settings, IClock clock, IUiDispatcher ui,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(updater);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(ui);
        _updater = updater;
        _clock = clock;
        _ui = ui;
        _delay = delay ?? Task.Delay;
        _settings = new UpdateSettings(settings, _lock);
        _rest = new UpdateState(updater.IsInstalled ? UpdatePhase.Idle : UpdatePhase.NotInstalled);
    }

    /// <summary>Something below changed. On the UI thread.</summary>
    public event Action? Changed;

    public UpdateState State
    {
        get { lock (_lock) return _busy ?? _rest; }
    }

    /// <summary>What is downloaded and can be installed.</summary>
    public ReadyUpdate? Ready
    {
        get { lock (_lock) return _ready; }
    }

    /// <summary>How many looks have come to an end, well or not: what was said about before one is old after it.</summary>
    internal int FinishedLooks
    {
        get { lock (_lock) return _finishedLooks; }
    }

    /// <summary>When a look last got an answer, in ms since 1970.</summary>
    public long? LastLook => _settings.LastLook;

    public bool Automatic => _settings.Automatic;

    /// <summary>Whether test versions are got: by choice, or else because the running version is one.</summary>
    public bool Tests => _settings.Tests;

    /// <summary>
    /// Whether closing may have something to install, told without a wait, for the UI thread. Another window may have
    /// downloaded or deleted since this one looked, so what is ready, and whether it is installed, is asked by
    /// <see cref="InstallAsync"/>.
    /// </summary>
    public bool MayInstallOnClose => _updater.IsInstalled && Automatic && _updater.HasSignedList;

    /// <summary>
    /// Read one by one, the properties above can tell of two states: a worker changes them at any time.
    /// </summary>
    internal UpdateSnapshot Snapshot()
    {
        // The settings share the lock.
        lock (_lock)
        {
            return new(State, _ready, _finishedLooks, LastLook, Automatic, Tests,
                _settings.TestsChoice is null && _settings.KnownTest);
        }
    }

    /// <summary>Completes when no look runs.</summary>
    internal Task WhenIdle
    {
        get { lock (_lock) return _look; }
    }

    /// <summary>The hourly loop that <see cref="Start"/> begins; it ends with closing.</summary>
    internal Task Loop
    {
        get { lock (_lock) return _loop; }
    }

    /// <summary>Once, after the first page: what is there already, and from then on the looks.</summary>
    public void Start()
    {
        if (!_updater.IsInstalled) return;
        lock (_lock)
        {
            if (_started || _disposed) return;
            _started = true;
        }

        var loop = Task.Run(RunAsync);
        lock (_lock) _loop = loop;
    }

    public async Task SetAutomaticAsync(bool on)
    {
        var write = _settings.SetAutomaticAsync(on);
        Raise();
        try
        {
            await write.ConfigureAwait(false);
        }
        catch
        {
            Raise();
            throw;
        }

        bool due;
        lock (_lock) due = Automatic && IsLookDue(atStart: false);
        if (on && due) _ = LookAsync(byHand: false);
    }

    public async Task SetTestsAsync(bool on)
    {
        Task write;
        lock (_lock)
        {
            write = _settings.SetTestsAsync(on);
            // Something else is asked for now: an earlier fault says nothing about it.
            _lasting = null;
        }

        Raise();
        try
        {
            await write.ConfigureAwait(false);
        }
        catch
        {
            lock (_lock)
            {
                // A look may have read the switch while it was not yet known that it cannot be written.
                if (_lookCancel is not null) _again = true;
                else _retry = true;
            }

            Raise();
            throw;
        }

        lock (_lock)
        {
            _withdraw = !on;
            if (_lookCancel is not null)
            {
                // It asked with the old setting, perhaps: once more when it is through.
                _again = true;
                return;
            }

            if (!Automatic)
            {
                // Still to be asked, for when updates are switched on again.
                _retry = true;
                // Now only so that a test version that is ready is withdrawn.
                if (on || (_known && _ready is null)) return;
            }
        }

        _ = LookAsync(byHand: false);
    }

    public Task CheckNowAsync() => LookAsync(byHand: true);

    /// <summary>
    /// Before a restart closes anything: asks the disk once more, because another window may have deleted the download.
    /// Null when something is ready; <see cref="UpdateProblem.Damaged"/> when nothing is, which <see cref="State"/> then
    /// says too. A running look is cancelled first, as the install would. Never throws.
    /// </summary>
    public async Task<UpdateProblem?> CheckReadyAsync()
    {
        if (!_updater.IsInstalled) return UpdateProblem.NotInstalled;
        CancellationTokenSource? cancel;
        Task look;
        lock (_lock) (cancel, look) = (_lookCancel, _look);
        cancel?.Cancel();
        try
        {
            await look.ConfigureAwait(false);
            if (await Task.Run(_updater.UpdateRuns).ConfigureAwait(false)) return UpdateProblem.InUse;
            await AskDiskAsync(again: true, _closing.Token).ConfigureAwait(false);
        }
        catch (UpdateException e)
        {
            return e.Problem;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The update could not be checked: {e.GetType().Name}");
            return UpdateProblem.NotInstalled;
        }

        return Ready is null ? UpdateProblem.Damaged : null;
    }

    /// <summary>
    /// Starts the update program for what is ready; null when it was started, else why not. A running look is cancelled
    /// first. Never throws. It does not ask for other copies first: the updater does, just before the start
    /// (<see cref="UpdateProblem.InUse"/>).
    /// </summary>
    /// <param name="restart">
    /// False for the install of an ordinary close: the settings and the disk are asked again first, and nothing is
    /// installed (<see cref="UpdateProblem.NotInstalled"/>) with automatic updates off or for the version that was tried.
    /// </param>
    /// <param name="ct">
    /// Gives the install up: unless the update program was started already, nothing is started, the note of the
    /// version goes back, and the answer is <see cref="UpdateProblem.NotInstalled"/>. Who cancelled tells that apart
    /// by the token.
    /// </param>
    public Task<UpdateProblem?> InstallAsync(bool restart, CancellationToken ct = default)
    {
        if (!_updater.IsInstalled) return Task.FromResult<UpdateProblem?>(UpdateProblem.NotInstalled);

        CancellationTokenSource? cancel;
        Task look;
        TaskCompletionSource<UpdateProblem?> done;
        lock (_lock)
        {
            // One update program only.
            if (_install is { } running) return running;
            _installing = true;
            done = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _install = done.Task;
            cancel = _lookCancel;
            look = _look;
        }

        cancel?.Cancel();
        _ = Task.Run(async () =>
        {
            var problem = await InstallAfterAsync(look, restart, ct).ConfigureAwait(false);
            if (problem is not null)
            {
                lock (_lock)
                {
                    _installing = false;
                    _install = null;
                }
            }

            done.SetResult(problem);
        });
        return done.Task;
    }

    public bool OtherCopyRuns() => _updater.OtherCopyRuns();

    public bool UpdateRuns() => _updater.UpdateRuns();

    public async Task WaitForUpdateAsync(CancellationToken ct)
    {
        while (await Task.Run(_updater.UpdateRuns, ct).ConfigureAwait(false))
        {
            await _delay(BetweenUpdateRuns, ct).ConfigureAwait(false);
        }
    }

    /// <summary>The clock of the waits, for who limits one of the calls here.</summary>
    internal Task Delay(TimeSpan span, CancellationToken ct) => _delay(span, ct);

    /// <summary>
    /// Cancels a look and does not wait for it; waits for an install that runs, which may still take back its note, and
    /// for the settings that are being written. An install that hangs never ends: who must go on limits the wait.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? look;
        Task? install;
        lock (_lock)
        {
            _disposed = true;
            look = _lookCancel;
            install = _install;
        }

        // Not under the lock: what waits for the cancel runs on this thread.
        _closing.Cancel();
        look?.Cancel();
        if (install is not null) await install.ConfigureAwait(false);
        // Asked after the install: it writes to the end.
        await _settings.Pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>
    /// Reads the settings again. Throws, and changes nothing, when the file cannot be read.
    /// </summary>
    internal async Task ReadSettingsAsync()
    {
        var before = _settings.Tried;
        await _settings.ReadAsync().ConfigureAwait(false);
        lock (_lock)
        {
            if (_settings.Tried != before && _ready is not null) _rest = Settled();
        }

        Raise();
    }

    /// <summary>
    /// Whether it is time to look: at start when the last look is 12 hours old, while running when it is a day old. A time
    /// in the future is a wrong clock, then or now.
    /// </summary>
    internal static bool IsDue(long? last, long now, bool atStart) =>
        last is not { } then || then > now
        || then <= now - (long)TimeSpan.FromHours(atStart ? 12 : 24).TotalMilliseconds;

    private async Task RunAsync()
    {
        var ct = _closing.Token;
        var judged = false;
        try
        {
            await Guarded(async () =>
            {
                await JudgeOnceAsync().ConfigureAwait(false);
                await AskDiskAsync(again: false, ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
            await _delay(FirstLook, ct).ConfigureAwait(false);
            for (var atStart = true; !ct.IsCancellationRequested; atStart = false)
            {
                await Guarded(async () =>
                {
                    // Another window may have changed the settings, and what lies on disk.
                    await ReadSettingsAsync().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    bool due;
                    lock (_lock) due = Automatic && IsLookDue(atStart);
                    try
                    {
                        await JudgeOnceAsync().ConfigureAwait(false);
                        await AskDiskAsync(again: !atStart, ct).ConfigureAwait(false);
                    }
                    catch when (due)
                    {
                        // The look that was due is still to come, also once the 12 hours of a start no longer count.
                        lock (_lock) _retry = true;
                        throw;
                    }

                    if (due) await LookAsync(byHand: false).ConfigureAwait(false);
                }).ConfigureAwait(false);
                await _delay(BetweenChecks, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // closing
        }

        // In the first turn that gets this far.
        async Task JudgeOnceAsync()
        {
            if (judged) return;
            // Nothing is judged or asked while the update program still changes the program folder.
            await WaitForUpdateAsync(ct).ConfigureAwait(false);
            JudgeTried();
            judged = true;
        }

        // The loop lives as long as the app: nothing that one turn throws may end it.
        async Task Guarded(Func<Task> turn)
        {
            try
            {
                await turn().ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (!ct.IsCancellationRequested) Trace.TraceWarning($"The check for updates failed: {e.GetType().Name}");
            }
        }
    }

    // Whether the version that was about to be installed is the one that runs now.
    private void JudgeTried()
    {
        lock (_lock)
        {
            if (_settings.Tried is not { } tried) return;
            if (AppVersion.Current >= tried) _ = _settings.PutBackTriedAsync(null);
            // A look that was asked for may be through already: what it found stays.
            else _rest = _ready is null ? NotInstalled(tried) : Settled();
        }

        Raise();
    }

    // Under the lock. A lasting fault would cost the whole download again every hour: a day then. At a start with no choice
    // about test versions it also matters whether this version is one: asked for when that is not known, as after an update.
    private bool IsLookDue(bool atStart) =>
        _lasting is { } at ? IsDue(at, _clock.NowMs, atStart: false)
        : _retry || (atStart && _settings.TestsChoice is null && !_settings.MarkKnown)
            || IsDue(_settings.LastLook, _clock.NowMs, atStart);

    // What is on disk; again: also when it was asked before.
    private async Task AskDiskAsync(bool again, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_lock)
            {
                if (_installing || (_known && !again)) return;
            }

            await AskAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    // Under the gate.
    private async Task AskAsync(CancellationToken ct)
    {
        lock (_lock) _known = false;
        var ready = await _updater.ReadyAsync(ct).ConfigureAwait(false);
        lock (_lock)
        {
            _known = true;
            SetReady(ready);
        }

        Raise();
    }

    private Task LookAsync(bool byHand)
    {
        if (!_updater.IsInstalled) return Task.CompletedTask;

        Task look;
        lock (_lock)
        {
            if (_installing)
            {
                // Should the install fail, the next turn of the loop looks.
                _retry = true;
                return Task.CompletedTask;
            }

            if (_disposed) return Task.CompletedTask;
            _byHand |= byHand;
            if (_lookCancel is not null) return _look;

            var cancel = new CancellationTokenSource();   // no timer and no link: nothing to dispose
            _lookCancel = cancel;
            _busy = new UpdateState(UpdatePhase.Checking);
            look = _look = Task.Run(() => RunLookAsync(cancel));
        }

        Raise();
        return look;
    }

    // The running look. Never throws.
    private async Task RunLookAsync(CancellationTokenSource cancel)
    {
        var ct = cancel.Token;
        while (true)
        {
            UpdateProblem? problem = null;
            var cancelled = false;
            var stopped = false;
            try
            {
                stopped = !await FindAndFetchAsync(cancel, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                cancelled = true;
            }
            catch (UpdateException e)
            {
                problem = e.Problem;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Looking for an update failed: {e.GetType().Name}");
                problem = UpdateProblem.Unreadable;
            }

            Task? write = null;
            if (problem is null && !cancelled && !stopped)
            {
                lock (_lock)
                {
                    (_retry, _lasting) = (false, null);
                    write = _settings.LookedAsync(_clock.NowMs);
                }
            }

            // Not written: the next start looks once more, that is all.
            if (write is not null) await write.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

            bool again;
            lock (_lock)
            {
                if (problem is UpdateProblem.Offline or UpdateProblem.Limit or UpdateProblem.Server or UpdateProblem.InUse)
                {
                    (_retry, _lasting) = (true, null);
                }
                else if (problem is not null)
                {
                    (_retry, _lasting) = (false, _clock.NowMs);
                }
                else if (cancelled)
                {
                    _retry = true;
                }

                // Stopped, but since then somebody asked, or updates were switched on again.
                again = (_again || (stopped && (_byHand || Automatic))) && !cancelled;
                _again = false;
                if (again)
                {
                    _busy = new UpdateState(UpdatePhase.Checking);
                }
                else
                {
                    // A look that failed by itself leaves what was said before.
                    if (problem is null && !cancelled && !stopped) _rest = Settled();
                    else if (problem is not null && _byHand) _rest = new UpdateState(UpdatePhase.Failed, Problem: problem);
                    if (!cancelled && !stopped) _finishedLooks++;
                    _busy = null;
                    _byHand = false;
                    _withdraw = false;
                    _lookCancel = null;
                }
            }

            Raise();
            if (!again) return;
        }
    }

    // False when it stopped short of a full answer: a look by itself, with updates switched off. Such a look still asks
    // after test versions were switched off, to withdraw what is no longer offered, and downloads nothing.
    private async Task<bool> FindAndFetchAsync(CancellationTokenSource cancel, CancellationToken ct)
    {
        // Not while the update program changes the program folder.
        await WaitForUpdateAsync(ct).ConfigureAwait(false);
        // Another window may have changed the settings. When they cannot be read, this window's hold.
        await ReadSettingsAsync().WaitAsync(ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        ct.ThrowIfCancellationRequested();
        bool withdrawOnly;
        lock (_lock)
        {
            withdrawOnly = !_byHand && !Automatic;
            if (withdrawOnly && !_withdraw) return false;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            bool known;
            lock (_lock) known = _known;
            if (!known) await AskAsync(ct).ConfigureAwait(false);
            if (withdrawOnly && Ready is null) return false;
            var answer = await _updater.FindAsync(_settings.TestsChoice, _settings.KnownTest, ct).ConfigureAwait(false);
            if (answer.InstalledIsTest is { } isTest)
            {
                // Before the download: it is kept however that ends.
                var (settled, saved) = _settings.SawMark(isTest);
                Raise();
                await saved.WaitAsync(ct).ConfigureAwait(false);
                // The answer was picked for every test version, perhaps: that could lead past the finished one.
                if (settled)
                {
                    answer = await _updater.FindAsync(_settings.TestsChoice, _settings.KnownTest, ct).ConfigureAwait(false);
                }
            }

            var offer = answer.Offer;
            var ready = Ready;
            if (offer is null ? ready is null : ready == new ReadyUpdate(offer.List.Version, offer.List.Sha256))
            {
                // A test version may have been released since it was downloaded.
                if (offer is not null) lock (_lock) _released = !offer.Test;
                return true;
            }

            // A released version that is older than the one offered stays; the newer one is still to be done. A test
            // version goes: test versions are not wanted any more.
            if (withdrawOnly && offer is not null && ready is not null && ready.Version < offer.List.Version)
            {
                bool released;
                lock (_lock)
                {
                    released = _released;
                    if (released) _retry = true;
                }

                if (released) return false;
            }

            try
            {
                if (offer is null || withdrawOnly)
                {
                    // Withdrawn.
                    await _updater.DiscardAsync().ConfigureAwait(false);
                    lock (_lock)
                    {
                        SetReady(null);
                        // Another one is offered and not fetched: "Up to date" would be untrue.
                        if (offer is not null) _rest = new UpdateState(UpdatePhase.Idle, offer.List.Version);
                    }
                }
                else
                {
                    var version = offer.List.Version;
                    lock (_lock) _busy = new UpdateState(UpdatePhase.Downloading, version);
                    Raise();
                    var fetched = await _updater
                        .DownloadAsync(offer, new Percent(this, cancel, version), ct).ConfigureAwait(false);
                    lock (_lock)
                    {
                        SetReady(fetched);
                        _released = !offer.Test;
                    }
                }
            }
            catch
            {
                // What was ready may be gone. After a cancel the next one who needs it asks: an install must not wait.
                lock (_lock) _known = false;
                if (!ct.IsCancellationRequested)
                {
                    try
                    {
                        await AskAsync(ct).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is UpdateException or OperationCanceledException)
                    {
                        // Still not known: the next turn of the loop asks.
                    }
                }

                throw;
            }

            if (withdrawOnly && offer is not null)
            {
                // Another one is offered and was not downloaded: still to be done.
                lock (_lock) _retry = true;
                return false;
            }

            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<UpdateProblem?> InstallAfterAsync(Task look, bool restart, CancellationToken ct)
    {
        try
        {
            // Neither a look nor the gate is waited for once the install is given up.
            await look.WaitAsync(ct).ConfigureAwait(false);
            await _gate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return UpdateProblem.NotInstalled;
        }

        try
        {
            if (!restart)
            {
                // Another window may have switched updates off, installed, or changed what is downloaded.
                if (_updater.UpdateRuns()) return UpdateProblem.InUse;
                await ReadSettingsAsync().WaitAsync(ct).ConfigureAwait(false);
                await AskAsync(ct).ConfigureAwait(false);
            }
            else
            {
                bool known;
                lock (_lock) known = _known;
                if (!known) await AskAsync(ct).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            if (Ready is not { } ready) return UpdateProblem.Damaged;
            if (!restart && (!Automatic || ready.Version == _settings.Tried)) return UpdateProblem.NotInstalled;

            // Noted first: without the note a version that does not install would be tried at every close.
            var earlier = _settings.Tried;
            try
            {
                await _settings.NoteTriedAsync(ready.Version).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                Trace.TraceWarning($"The update was not started, its note could not be written: {e.GetType().Name}");
                return UpdateException.OfFile(e).Problem;
            }

            try
            {
                await _updater.InstallAsync(ready, restart, ct).ConfigureAwait(false);
                return null;
            }
            catch (Exception failure)
            {
                // Given up, or the check before the update program failed: nothing says that this version does not install.
                var givenUp = failure is OperationCanceledException && ct.IsCancellationRequested;
                if (givenUp || failure is UpdateException { Problem: not UpdateProblem.NotInstalled })
                {
                    // Not written: the next start says that it was not installed, and Restart now still tries it.
                    await _settings.PutBackTriedAsync(earlier).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }

                lock (_lock)
                {
                    _known = false;
                    _rest = Settled();
                }

                // Not after giving up: who waits for that must not wait for the disk. The next turn of the loop asks.
                if (!givenUp)
                {
                    try
                    {
                        await AskAsync(ct).ConfigureAwait(false);
                    }
                    catch (UpdateException)
                    {
                        // Still not known: the next turn of the loop asks.
                    }
                }

                throw;
            }
        }
        catch (UpdateException e)
        {
            return e.Problem;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return UpdateProblem.NotInstalled;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The update could not be started: {e.GetType().Name}");
            return UpdateProblem.NotInstalled;
        }
        finally
        {
            _gate.Release();
            Raise();
        }
    }

    // Under the lock.
    private void SetReady(ReadyUpdate? ready)
    {
        if (ready == _ready) return;
        (_ready, _released) = (ready, false);
        _rest = Settled();
    }

    // Under the lock: what is said when nothing runs and nothing went wrong just now.
    private UpdateState Settled() =>
        _ready is not { } ready ? new UpdateState(UpdatePhase.Idle)
        : ready.Version == _settings.Tried ? NotInstalled(ready.Version)
        : new UpdateState(UpdatePhase.Ready, ready.Version);

    private static UpdateState NotInstalled(Version tried) =>
        new(UpdatePhase.Failed, tried, Problem: UpdateProblem.NotInstalled);

    private void Raise()
    {
        if (!_closing.IsCancellationRequested) _ui.Post(() => Changed?.Invoke());
    }

    // Not Progress<T>: that would tell later, and on a thread of its own choosing.
    private sealed class Percent(UpdateService service, CancellationTokenSource look, Version version) : IProgress<int>
    {
        public void Report(int value)
        {
            lock (service._lock)
            {
                // Late, or of a look that is over.
                if (service._lookCancel != look || service._busy is not { Phase: UpdatePhase.Downloading } busy
                    || busy.Version != version || busy.Percent == value)
                {
                    return;
                }

                service._busy = busy with { Percent = value };
            }

            service.Raise();
        }
    }
}
