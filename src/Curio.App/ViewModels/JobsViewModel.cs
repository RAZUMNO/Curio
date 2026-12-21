using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Import;
using Curio.Core.Jobs;

namespace Curio.App.ViewModels;

/// <summary>
/// The Jobs panel: every batch the job store still holds, its progress and, once all its jobs ended, its report.
/// <para>
/// The store is the truth: the scheduler saves a job's state before it says so, so a change only marks the panel dirty and
/// a worker reads the counts again, at most once per <see cref="Interval"/>, then posts one update to the UI. A change that
/// comes while it reads is read on the next turn, so none is lost.
/// </para>
/// <para>
/// A batch whose jobs are still being added (<see cref="TrackEnqueue"/>) is never finished, however many of them ended.
/// <see cref="CloseAsync"/> (the library is closing) stops everything; nothing of this panel changes after it.
/// Properties and <see cref="Batches"/> change on the UI thread only.
/// </para>
/// </summary>
public sealed partial class JobsViewModel : ObservableObject
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);

    private readonly LibraryHost _host;
    private readonly UiContext _ui;
    private readonly RightPaneViewModel _rightPane;
    private readonly CancellationTokenSource _closing = new();
    private readonly Task _loop;
    private readonly Dictionary<long, BatchViewModel> _byId = [];   // UI thread

    private readonly object _lock = new();   // the five below and _operations
    private readonly Dictionary<long, int> _enqueuing = [];   // batch -> the jobs it will have
    private readonly HashSet<long> _tracked = [];             // batches added in this session: their end is news
    private readonly HashSet<long> _cancelWhenEnqueued = [];
    private readonly HashSet<long> _dismissed = [];
    private readonly HashSet<long> _ended = [];               // jobs that ended while the panel was listening
    private readonly List<Task> _operations = [];             // cancels and dismissals that use the library
    private int _generation;                                  // counts every start and end of an enqueue

    private readonly Dictionary<long, Known> _known = [];     // worker loop only
    private string? _postedActivity;                          // worker loop only
    private int _dirty = 1;
    private volatile bool _closed;

    /// <param name="firstLook">Test seam: the first read of the store waits for it.</param>
    internal JobsViewModel(LibraryHost host, UiContext ui, RightPaneViewModel rightPane, Task? firstLook)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(rightPane);
        _host = host;
        _ui = ui;
        _rightPane = rightPane;
        host.Scheduler.StateChanged += OnStateChanged;   // before the first read, so that no change falls between
        var ct = _closing.Token;
        _loop = Task.Run(async () =>
        {
            if (firstLook is not null) await firstLook.ConfigureAwait(false);
            await RunAsync(ct).ConfigureAwait(false);
        }, CancellationToken.None);
    }

    public JobsViewModel(LibraryHost host, UiContext ui, RightPaneViewModel rightPane)
        : this(host, ui, rightPane, null)
    {
    }

    /// <summary>True from <see cref="CloseAsync"/> on.</summary>
    internal bool IsClosed => _closed;

    /// <summary>The batches, newest first.</summary>
    public ObservableCollection<BatchViewModel> Batches { get; } = [];

    /// <summary>"Importing 34 of 120…" over the running batches; null when none runs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoBatches))]
    public partial string? ActivityText { get; private set; }

    public bool HasNoBatches => Batches.Count == 0;

    /// <summary>A batch that ran while the library was open has ended (UI thread).</summary>
    public event Action<long>? BatchFinished;

    /// <summary>
    /// <paramref name="total"/> jobs of batch <paramref name="batchId"/> are about to be added, in slices: dispose the result
    /// once they are all in (or adding failed). Any thread.
    /// </summary>
    public IDisposable TrackEnqueue(long batchId, int total)
    {
        lock (_lock)
        {
            _enqueuing[batchId] = total;
            _tracked.Add(batchId);
            _generation++;
        }

        MarkDirty();
        return new Enqueue(this, batchId);
    }

    /// <summary>Stops listening, the worker and the running cancels and dismissals; completes when they let go of the library.</summary>
    public Task CloseAsync()
    {
        _closed = true;
        _host.Scheduler.StateChanged -= OnStateChanged;
        _closing.Cancel();
        lock (_lock) return Task.WhenAll([_loop, .. _operations]);
    }

    private void OnStateChanged(long id, JobState state, string? detail)
    {
        if (state is JobState.Done or JobState.Failed or JobState.Cancelled)
        {
            lock (_lock) _ended.Add(id);
        }

        MarkDirty();
    }

    private void MarkDirty() => Interlocked.Exchange(ref _dirty, 1);

    // ---- the worker

    private async Task RunAsync(CancellationToken ct)
    {
        var first = true;
        while (!ct.IsCancellationRequested)
        {
            if (Interlocked.Exchange(ref _dirty, 0) == 1)
            {
                try
                {
                    await RefreshAsync(first, ct).ConfigureAwait(false);
                    first = false;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    Trace.TraceWarning($"Jobs: the batches could not be read, trying again: {e.Message}");
                    MarkDirty();
                }
            }

            try
            {
                await Task.Delay(Interval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task RefreshAsync(bool first, CancellationToken ct)
    {
        int generation;
        Dictionary<long, int> enqueuing;
        HashSet<long> tracked, dismissed;
        lock (_lock)
        {
            generation = _generation;
            enqueuing = new(_enqueuing);
            tracked = [.. _tracked];
            dismissed = [.. _dismissed];
        }

        var ids = new SortedSet<long>(await _host.Jobs.ListOpenBatchIdsAsync().ConfigureAwait(false));
        ids.UnionWith(enqueuing.Keys);
        ids.UnionWith(_known.Keys);

        var changes = new List<Change>();
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            var seen = _known.TryGetValue(id, out var known);
            if (dismissed.Contains(id))
            {
                _known.Remove(id);
                continue;
            }

            if (seen && known.Finished) continue;
            var (total, done) = await _host.Jobs.CountBatchAsync(id).ConfigureAwait(false);
            var adding = enqueuing.TryGetValue(id, out var expected);
            if (total == 0 && !adding)
            {
                if (_known.Remove(id)) changes.Add(new Change(id, 0, 0, Removed: true));
                continue;
            }

            if (adding) total = Math.Max(total, expected);
            var finished = !adding && done == total;
            if (finished)
            {
                // A slice may have been added between the count and here: only a turn without an enqueue can end a batch.
                lock (_lock) finished = generation == _generation;
                if (!finished) MarkDirty();
            }

            var next = new Known(done, total, finished);
            if (seen && known == next) continue;
            var change = new Change(id, done, total);
            if (finished)
            {
                var jobs = await _host.Jobs.ListBatchAsync(id).ConfigureAwait(false);
                var report = ImportReport.FromJobs(jobs);
                bool ran;
                lock (_lock) ran = jobs.Any(j => _ended.Contains(j.Id));
                change = change with
                {
                    Report = report,
                    Headline = ImportReportText.Headline(report),
                    KeptLines = ImportReportText.Originals(report),
                    Problems = Rows(report),
                    // What had ended before the panel existed is old news.
                    Announce = !first || tracked.Contains(id) || ran,
                };
            }

            _known[id] = next;
            changes.Add(change);
        }

        var running = _known.Values.Where(k => !k.Finished).ToList();
        var activity = running.Count == 0
            ? null
            : string.Format(CultureInfo.CurrentCulture, Strings.StatusImporting, running.Sum(k => k.Done), running.Sum(k => k.Total));
        if (changes.Count == 0 && activity == _postedActivity) return;
        _postedActivity = activity;
        _ui.Dispatcher.Post(() => Apply(changes, activity));
    }

    private IReadOnlyList<ReportProblemRow> Rows(ImportReport report)
    {
        var review = new RelayCommand(() => _rightPane.SelectedTab = RightPaneTab.Review);
        return [.. report.Problems.Select(line =>
        {
            var original = ImportReportText.RowOriginal(line.Original);
            var held = line.Kind == nameof(ImportOutcomeKind.HeldForReview);
            var needsReason = line.Reason is not null || original is null || held
                              || line.Kind is nameof(ImportOutcomeKind.Failed) or nameof(ImportOutcomeKind.Skipped);
            var text = string.Join(' ', new[] { needsReason ? ReasonText.For(line.Kind, line.Reason) : null, original }.Where(t => t is not null));
            return new ReportProblemRow(Path.GetFileName(line.SourcePath), text, held) { Review = held ? review : null };
        })];
    }

    // ---- the UI thread

    private void Apply(List<Change> changes, string? activity)
    {
        if (_closed) return;
        var finished = new List<BatchViewModel>();
        foreach (var change in changes)
        {
            lock (_lock)
            {
                if (_dismissed.Contains(change.BatchId)) continue;
            }

            if (change.Removed)
            {
                if (_byId.Remove(change.BatchId, out var gone)) Batches.Remove(gone);
                continue;
            }

            if (!_byId.TryGetValue(change.BatchId, out var batch))
            {
                batch = new BatchViewModel(change.BatchId, CancelAsync, DismissAsync);
                _byId[change.BatchId] = batch;
                var at = 0;
                while (at < Batches.Count && Batches[at].BatchId > change.BatchId) at++;
                Batches.Insert(at, batch);
            }

            batch.Total = change.Total;
            batch.Done = change.Done;
            if (change.Report is null) continue;
            batch.Report = change.Report;
            batch.Headline = change.Headline;
            batch.KeptLines = change.KeptLines;
            batch.Problems = change.Problems;
            batch.Finished = true;
            if (change.Announce) finished.Add(batch);
        }

        ActivityText = activity;
        OnPropertyChanged(nameof(HasNoBatches));
        foreach (var batch in finished)
        {
            BatchFinished?.Invoke(batch.BatchId);
            _ui.Toasts.Show(new ToastMessage(ImportReportText.Toast(batch.Report!),
                [new ToastAction(Strings.ToastShowReport, () => ShowReport(batch))]) { IsReport = true });
        }
    }

    private Task ShowReport(BatchViewModel batch)
    {
        if (!_closed)
        {
            _rightPane.SelectedTab = RightPaneTab.Jobs;
            batch.IsExpanded = true;
        }

        return Task.CompletedTask;
    }

    // Finished jobs keep their results; queued and running ones are cancelled.
    private Task CancelAsync(long batchId)
    {
        lock (_lock)
        {
            if (_enqueuing.ContainsKey(batchId)) _cancelWhenEnqueued.Add(batchId);   // the slices still to come, too
        }

        return Run(() => CancelJobsAsync(batchId), "cancelled");
    }

    private async Task CancelJobsAsync(long batchId)
    {
        var jobs = await _host.Jobs.ListBatchAsync(batchId).ConfigureAwait(false);
        // Last first: queued jobs leave the queue before a free slot reaches them.
        for (var i = jobs.Count - 1; i >= 0 && !_closed; i--)
        {
            if (jobs[i].State is JobState.Queued or JobState.Running) _host.Scheduler.Cancel(jobs[i].Id);
        }

        MarkDirty();
    }

    private async Task DismissAsync(BatchViewModel batch)
    {
        lock (_lock) _dismissed.Add(batch.BatchId);
        var deleted = false;
        await Run(async () =>
        {
            await _host.Jobs.DeleteBatchAsync(batch.BatchId).ConfigureAwait(false);
            deleted = true;
        }, "dismissed");
        if (!deleted)
        {
            lock (_lock) _dismissed.Remove(batch.BatchId);
            return;
        }

        _ui.Dispatcher.Post(() =>
        {
            if (_closed || !_byId.Remove(batch.BatchId)) return;
            Batches.Remove(batch);
            OnPropertyChanged(nameof(HasNoBatches));
        });
    }

    // Runs library work off the UI thread, remembered so that closing waits for it; a failure is told in a toast.
    private Task Run(Func<Task> work, string what)
    {
        lock (_lock)
        {
            if (_closed) return Task.CompletedTask;
            _operations.RemoveAll(t => t.IsCompleted);
            var task = Task.Run(async () =>
            {
                try
                {
                    await work().ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    Trace.TraceWarning($"Jobs: the batch could not be {what}: {e}");
                    _ui.Toasts.Show(new ToastMessage(string.Format(CultureInfo.CurrentCulture, Strings.ToastActionFailed, e.Message), []));
                }
            });
            _operations.Add(task);
            return task;
        }
    }

    private readonly record struct Known(int Done, int Total, bool Finished);

    private sealed record Change(long BatchId, int Done, int Total, bool Removed = false)
    {
        public ImportReport? Report { get; init; }

        public IReadOnlyList<string> Headline { get; init; } = [];

        public IReadOnlyList<string> KeptLines { get; init; } = [];

        public IReadOnlyList<ReportProblemRow> Problems { get; init; } = [];

        public bool Announce { get; init; }
    }

    private sealed class Enqueue(JobsViewModel owner, long batchId) : IDisposable
    {
        public void Dispose()
        {
            bool cancel;
            lock (owner._lock)
            {
                owner._enqueuing.Remove(batchId);
                cancel = owner._cancelWhenEnqueued.Remove(batchId);
                owner._generation++;
            }

            owner.MarkDirty();
            if (cancel) _ = owner.CancelAsync(batchId);
        }
    }
}
