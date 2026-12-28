using System.Diagnostics;
using Curio.Core.Updates;

namespace Curio.App.Services;

/// <summary>
/// The settings about updates as this window knows them (MU spec §7). The writes follow each other, off the
/// caller's thread. Another Curio window writes the same file, so they are also read again; a read takes its place in
/// the same line, and what this window asked to write meanwhile wins over what was read.
/// </summary>
/// <param name="gate">The lock of the owner, so that it sees these and its own state in one piece.</param>
internal sealed class UpdateSettings
{
    private readonly AppSettingsStore _store;
    private readonly Lock _gate;

    // All of the below under _gate.
    private bool _automatic;
    private bool _storedAutomatic;
    private bool? _tests, _storedTests;   // null: never chosen
    private int _automaticClicks, _testsClicks, _triedWrites;
    private Task _line = Task.CompletedTask;
    private long? _lastLook;
    private Version? _tried;
    private (string? Version, bool IsTest) _mark, _storedMark;
    private bool _markUnsaved;   // _mark was answered to this run and is not in the file: it counts over what is read
    private int? _openTick;      // the click that ticked the box before the running version's mark was known

    public UpdateSettings(AppSettingsStore store, Lock gate)
    {
        _store = store;
        _gate = gate;
        var stored = store.Load();
        _automatic = _storedAutomatic = stored.GetUpdates;
        _tests = _storedTests = stored.GetTestVersions;
        _lastLook = stored.LastUpdateLook;
        _tried = ReleaseVersion.Parse(stored.UpdateTried);
        _mark = _storedMark = (stored.UpdateMarkSeenFor, stored.UpdateMarkIsTest);
    }

    public bool Automatic
    {
        get { lock (_gate) return _automatic; }
    }

    /// <summary>The choice, or with none whether the running version is a test version.</summary>
    public bool Tests
    {
        get { lock (_gate) return _tests ?? KnownTest; }
    }

    /// <summary>The running version was shown as a test version when its release was last seen.</summary>
    public bool KnownTest
    {
        get { lock (_gate) return MarkKnown && _mark.IsTest; }
    }

    /// <summary>Its release was seen at some time, whatever it said.</summary>
    public bool MarkKnown
    {
        get { lock (_gate) return _mark.Version == AppVersion.Text; }
    }

    /// <summary>What the user chose about test versions; null to go by the running version.</summary>
    public bool? TestsChoice
    {
        get { lock (_gate) return _tests; }
    }

    public long? LastLook
    {
        get { lock (_gate) return _lastLook; }
    }

    /// <summary>The version that was about to be installed.</summary>
    public Version? Tried
    {
        get { lock (_gate) return _tried; }
    }

    /// <summary>Completes when everything asked for so far is written and read.</summary>
    public Task Pending
    {
        get { lock (_gate) return _line; }
    }

    /// <summary>Counts at once. When it cannot be written the task throws what the store threw, and it goes back.</summary>
    public Task SetAutomaticAsync(bool on)
    {
        lock (_gate)
        {
            _automatic = on;
            var click = ++_automaticClicks;
            return OrGoBack(Write(s => s with { GetUpdates = on }, () => _storedAutomatic = on), () =>
            {
                if (click == _automaticClicks) _automatic = _storedAutomatic;
            });
        }
    }

    /// <summary>
    /// As <see cref="SetAutomaticAsync"/>. On while a test version runs is no choice: test versions come until the finished
    /// one, as for who never touched the switch, so that switching it off and on again does not lead past it. While it is
    /// not known whether one runs, on is stored as such, and <see cref="SawMark"/> decides what it meant.
    /// </summary>
    public Task SetTestsAsync(bool on)
    {
        lock (_gate)
        {
            bool? choice = on && KnownTest ? null : on;
            _tests = choice;
            var click = ++_testsClicks;
            _openTick = on && !MarkKnown ? click : null;
            return OrGoBack(Write(s => s with { GetTestVersions = choice }, () => _storedTests = choice), () =>
            {
                if (click == _testsClicks) _tests = _storedTests;
            });
        }
    }

    /// <summary>
    /// What an answer said about the running version: counts at once, and is written when the file says something else.
    /// Not a click. A write that fails is passed over, and the next answer tries again.
    /// A tick made while the mark was not known, and still the last click, is made again when a test version runs.
    /// </summary>
    /// <returns>
    /// Settled: such a tick was taken as one on a test version, so the choice is another now. Saved: completes when what
    /// was to be written is through; it does not throw.
    /// </returns>
    public (bool Settled, Task Saved) SawMark(bool isTest)
    {
        lock (_gate)
        {
            var mark = (Version: AppVersion.Text, IsTest: isTest);
            _mark = mark;
            _markUnsaved = mark != _storedMark;
            var saved = Task.CompletedTask;
            if (_markUnsaved)
            {
                var write = Write(s => s with { UpdateMarkSeenFor = mark.Version, UpdateMarkIsTest = isTest }, () =>
                {
                    _storedMark = mark;
                    if (_mark == mark) _markUnsaved = false;
                });
                saved = PassOver(write, "The mark of this version");
            }

            var open = _openTick;
            _openTick = null;
            var settled = isTest && open == _testsClicks && _tests == true;
            if (settled) saved = Task.WhenAll(saved, PassOver(SetTestsAsync(true), "The choice about test versions"));
            return (settled, saved);
        }
    }

    private static async Task PassOver(Task write, string what)
    {
        try
        {
            await write.ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"{what} could not be saved: {e.GetType().Name}");
        }
    }

    public Task LookedAsync(long at)
    {
        lock (_gate)
        {
            _lastLook = at;
            return Write(s => s with { LastUpdateLook = at });
        }
    }

    /// <summary>The note before an install: it counts only once it is written.</summary>
    public Task NoteTriedAsync(Version version)
    {
        var text = ReleaseVersion.Text(version);
        lock (_gate)
        {
            _triedWrites++;
            return Write(s => s with { UpdateTried = text }, () => _tried = version);
        }
    }

    /// <summary>Takes a note back, or clears it: counts at once.</summary>
    public Task PutBackTriedAsync(Version? version)
    {
        var text = version is null ? null : ReleaseVersion.Text(version);
        lock (_gate)
        {
            _tried = version;
            _triedWrites++;
            return Write(s => s with { UpdateTried = text });
        }
    }

    /// <summary>
    /// Takes over what the file says now. A file that is gone or corrupt says nothing: this window keeps what it has.
    /// Throws when there is a file and it cannot be read: nothing changes then either.
    /// </summary>
    public Task ReadAsync()
    {
        lock (_gate)
        {
            var (automatic, tests, tried) = (_automaticClicks, _testsClicks, _triedWrites);
            return Follow(() =>
            {
                if (_store.LoadStored() is not { } stored) return;
                lock (_gate)
                {
                    // What this window asked to write after the read was asked for wins, value by value.
                    _storedAutomatic = stored.GetUpdates;
                    _storedTests = stored.GetTestVersions;
                    if (automatic == _automaticClicks) _automatic = _storedAutomatic;
                    if (tests == _testsClicks) _tests = _storedTests;
                    if (tried == _triedWrites) _tried = ReleaseVersion.Parse(stored.UpdateTried);
                    _storedMark = (stored.UpdateMarkSeenFor, stored.UpdateMarkIsTest);
                    if (!_markUnsaved) _mark = _storedMark;
                    // Never back: a look of this window may not have been written.
                    if (stored.LastUpdateLook is { } at && !(_lastLook >= at)) _lastLook = at;
                }
            });
        }
    }

    // Under the gate. What follows a write that worked runs under the gate too, and in the order of the writes.
    private Task Write(Func<AppSettings, AppSettings> change, Action? written = null)
    {
        return Follow(() =>
        {
            _store.Update(change);
            lock (_gate) written?.Invoke();
        });
    }

    // Under the gate.
    private Task Follow(Action next)
    {
        var before = _line;
        return _line = Task.Run(async () =>
        {
            await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            next();
        });
    }

    private async Task OrGoBack(Task write, Action goBack)
    {
        try
        {
            await write.ConfigureAwait(false);
        }
        catch
        {
            lock (_gate) goBack();
            throw;
        }
    }
}
