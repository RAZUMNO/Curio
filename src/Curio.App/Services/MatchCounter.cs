using System.Diagnostics;

namespace Curio.App.Services;

/// <summary>
/// Keeps <c>match_count</c> current (plan M2a, Task 20): one recount of everything as a maintenance step, then one
/// <see cref="Debounce"/> after the last of a run of changes, for the tags those named. Nothing is written before the step
/// ran, which it does only in a library that passed its integrity check. One recount at a time; each waits in
/// <c>between</c> while the user's own work runs. <see cref="DisposeAsync"/> stops it and waits.
/// </summary>
/// <param name="recompute">Recounts the given tags, or all for null (<see cref="Curio.Data.Tags.TagCounts.RecomputeMatchesAsync"/>).</param>
public sealed class MatchCounter(
    Func<IReadOnlyCollection<long>?, Func<CancellationToken, Task>, CancellationToken, Task> recompute,
    Func<TimeSpan, CancellationToken, Task> delay) : IAsyncDisposable
{
    public static readonly TimeSpan Debounce = TimeSpan.FromSeconds(1);

    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _closing = new();   // never disposed: a late step still links to it
    private readonly HashSet<long> _pending = [];
    private bool _all;
    private long _noted;
    private bool _running;                                        // a recount is under way or about to be: it takes what is pending
    private Func<CancellationToken, Task>? _between;              // set once the first run is over
    private Task _work = Task.CompletedTask;

    /// <summary>Counts were written. Raised on the counter's own thread.</summary>
    public event Action? Written;

    /// <summary>These tags changed: their files or their rules. From any thread.</summary>
    public void Note(IReadOnlyCollection<long> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (tags.Count == 0) return;
        lock (_lock)
        {
            _pending.UnionWith(tags);
            Noted();
        }
    }

    /// <summary>Too much changed to name it.</summary>
    public void NoteAll()
    {
        lock (_lock)
        {
            _all = true;
            Noted();
        }
    }

    /// <summary>The first run: recounts everything now. Changes noted from here on are recounted after it.</summary>
    public Task StartAsync(Func<CancellationToken, Task> between, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(between);
        lock (_lock)
        {
            if (_closing.IsCancellationRequested || _running || _between is not null) return Task.CompletedTask;
            _running = true;
            _all = false;   // the whole recount covers what was noted before it
            _pending.Clear();
            var first = FirstAsync(between, _noted, ct);
            _work = Quietly(first);
            return first;
        }
    }

    /// <summary>Completes when nothing is being recounted or waiting to be.</summary>
    internal Task WhenIdle
    {
        get
        {
            lock (_lock) return _work;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task work;
        lock (_lock)
        {
            _closing.Cancel();
            work = _work;
        }

        await work.ConfigureAwait(false);
    }

    private static async Task Quietly(Task task) => await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    // Under the lock.
    private void Noted()
    {
        _noted++;
        if (_between is not { } between || _running || _closing.IsCancellationRequested) return;
        _running = true;
        _work = Task.Run(() => FollowAsync(between));
    }

    private async Task FirstAsync(Func<CancellationToken, Task> between, long taken, CancellationToken ct)
    {
        await Task.Yield();   // never on the caller's lock
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _closing.Token);
        var stopped = false;
        var done = false;
        try
        {
            await RecountAsync(null, between, linked.Token).ConfigureAwait(false);
            done = true;
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            stopped = true;
            throw;
        }
        finally
        {
            lock (_lock)
            {
                _running = false;
                // A failure is the step's to report; later changes are still followed.
                if (!stopped)
                {
                    _between = between;
                    // A failed run is made up for by the next change, not at once.
                    var again = done ? _all || _pending.Count > 0 : _noted != taken;
                    _all |= !done;
                    if (again) Noted();
                }
            }
        }
    }

    private async Task RecountAsync(long[]? tags, Func<CancellationToken, Task> between, CancellationToken ct)
    {
        await recompute(tags, between, ct).ConfigureAwait(false);
        // A listener's fault is not the recount's: the counts are written.
        foreach (var listener in Written?.GetInvocationList() ?? [])
        {
            try
            {
                ((Action)listener)();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"A listener of the match counts failed: {e}");
            }
        }
    }

    private async Task FollowAsync(Func<CancellationToken, Task> between)
    {
        var ct = _closing.Token;
        try
        {
            while (true)
            {
                long seen;
                do
                {
                    lock (_lock) seen = _noted;
                    await delay(Debounce, ct).ConfigureAwait(false);
                }
                while (Changed(seen));

                long[]? tags;
                long taken;
                lock (_lock)
                {
                    if (!_all && _pending.Count == 0)
                    {
                        _running = false;
                        return;
                    }

                    taken = _noted;
                    tags = _all ? null : [.. _pending];
                    _all = false;
                    _pending.Clear();
                }

                try
                {
                    await RecountAsync(tags, between, ct).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
                {
                    // Not tried again by itself: the next change of any tag, or the next start, counts these too.
                    Trace.TraceWarning($"The match counts could not be worked out: {e}");
                    lock (_lock)
                    {
                        if (tags is null) _all = true;
                        else _pending.UnionWith(tags);
                        if (_noted != taken) continue;
                        _running = false;
                        return;
                    }
                }

                lock (_lock)
                {
                    if (_all || _pending.Count > 0) continue;
                    _running = false;
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // closing
        }

        bool Changed(long seen)
        {
            lock (_lock) return _noted != seen;
        }
    }
}
