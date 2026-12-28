using System.Diagnostics;
using Curio.Core.Updates;

namespace Curio.App.Services;

/// <summary>
/// The four settings about updates as this window knows them (MU spec §7). The writes follow each other, off the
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

    public UpdateSettings(AppSettingsStore store, Lock gate)
    {
        _store = store;
        _gate = gate;
        var stored = store.Load();
        _automatic = _storedAutomatic = stored.GetUpdates;
        _tests = _storedTests = stored.GetTestVersions;
        _lastLook = stored.LastUpdateLook;
        _tried = ReleaseVersion.Parse(stored.UpdateTried);
    }

    public bool Automatic
    {
        get { lock (_gate) return _automatic; }
    }

    public bool Tests
    {
        get { lock (_gate) return _tests == true; }
    }

    /// <summary>What the user chose about test versions; null for nothing yet.</summary>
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

    /// <summary>As <see cref="SetAutomaticAsync"/>.</summary>
    public Task SetTestsAsync(bool on)
    {
        lock (_gate)
        {
            _tests = on;
            var click = ++_testsClicks;
            return OrGoBack(Write(s => s with { GetTestVersions = on }, () => _storedTests = on), () =>
            {
                if (click == _testsClicks) _tests = _storedTests;
            });
        }
    }

    /// <summary>
    /// A test version runs and nobody chose: test versions are on from now, as if ticked, but it is no click. A choice of
    /// this window or of another one stays. A write that fails is passed over, and the next look tries again.
    /// </summary>
    /// <returns>Whether the file holds another window's "off".</returns>
    public async Task<bool> FollowTestsAsync()
    {
        Task write;
        int click;
        var kept = true;
        lock (_gate)
        {
            if (_tests is not null) return false;
            _tests = true;
            click = _testsClicks;
            write = Write(s =>
            {
                kept = s.GetTestVersions ?? true;
                return s with { GetTestVersions = kept };
            }, () =>
            {
                _storedTests = kept;
                if (click == _testsClicks) _tests = kept;
            });
        }

        try
        {
            await write.ConfigureAwait(false);
            return !kept;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The choice about test versions could not be saved: {e.GetType().Name}");
            lock (_gate)
            {
                if (click == _testsClicks) _tests = _storedTests;
            }

            return false;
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
