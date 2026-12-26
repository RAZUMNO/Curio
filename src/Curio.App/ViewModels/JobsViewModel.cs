using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Data.Export;

namespace Curio.App.ViewModels;

/// <summary>
/// The Jobs panel: every batch the job store still holds (imports and exports), its progress and, once all its jobs ended,
/// its report. <see cref="ActivityText"/>, <see cref="Progressed"/> and <see cref="BatchFinished"/> are about imports only.
/// <para>
/// The store is the truth: the scheduler saves a job's state before it says so, so a change only marks the panel dirty and
/// a worker reads the counts again, at most once per <see cref="Interval"/>, then posts one update to the UI. A change that
/// comes while it reads is read on the next turn, so none is lost.
/// </para>
/// <para>
/// A batch whose jobs are still being added (<see cref="TrackEnqueue"/>) is never finished, however many of them ended.
/// <see cref="CloseAsync"/> (the library is closing) stops the reading, and nothing of this panel changes after it; a cancel
/// the user asked for is still finished, so that it is not undone at the next open.
/// Properties and <see cref="Batches"/> change on the UI thread only.
/// </para>
/// </summary>
public sealed partial class JobsViewModel : ObservableObject
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);
    private const long ExportReadMs = 500;

    private readonly LibraryHost _host;
    private readonly UiContext _ui;
    private readonly RightPaneViewModel _rightPane;
    private readonly CancellationTokenSource _closing = new();
    private readonly Task _loop;
    private readonly Dictionary<long, BatchViewModel> _byId = [];   // UI thread
    private readonly HashSet<long> _announced = [];                 // UI thread

    private readonly object _lock = new();   // everything down to _firstLookDone
    private readonly Dictionary<long, int> _enqueuing = [];   // batch -> the jobs it will have
    private readonly HashSet<long> _tracked = [];             // batches added in this session: their end is news
    private readonly Dictionary<long, TaskCompletionSource> _cancelWhenEnqueued = [];   // done once the repeat cancel started
    private readonly HashSet<long> _dismissed = [];
    private readonly HashSet<long> _ended = [];               // jobs that ended before the first look was over
    private readonly List<Task> _operations = [];             // cancels and dismissals that use the library
    private int _generation;                                  // counts every start and end of an enqueue
    private bool _firstLookDone;

    private readonly Dictionary<long, Known> _known = [];     // worker loop only
    private string? _postedActivity;                          // worker loop only
    private readonly Dictionary<long, KnownExport> _exports = [];   // worker loop only
    private int _dirty = 1;
    private volatile bool _closed;
    private Task? _closingTask;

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
        host.Scheduler.PauseChanged += OnPauseChanged;
        ClearFinishedCommand = new AsyncRelayCommand(ClearFinishedAsync);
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

    /// <summary>Test seam: called on a worker before a store step of a batch ("read", "report", "cancel", "dismiss").</summary>
    internal Action<string, long>? StoreStepForTests { get; set; }

    /// <summary>Test seam: how many ended job ids are held.</summary>
    internal int RememberedEndedJobs
    {
        get
        {
            lock (_lock) return _ended.Count;
        }
    }

    /// <summary>Test seam: the clock that paces the reading of an export's progress, in milliseconds.</summary>
    internal Func<long> Now { get; set; } = () => Environment.TickCount64;

    /// <summary>Test seam: opens the file manager (called on a worker).</summary>
    internal Action<string> Reveal { get; set; } = RevealInFolder.Show;

    /// <summary>Dismisses every finished batch.</summary>
    public IAsyncRelayCommand ClearFinishedCommand { get; }

    public bool HasFinished => Batches.Any(b => b.Finished);

    /// <summary>A batch is at work or waits its turn. An export that is set aside is neither.</summary>
    public bool IsRunning => Batches.Any(b => b.Running && b is not ExportBatchViewModel { IsSetAside: true });

    /// <summary>True from <see cref="CloseAsync"/> on.</summary>
    internal bool IsClosed => _closed;

    /// <summary>The batches: those still running first, the newest first in each.</summary>
    public ObservableCollection<BatchViewModel> Batches { get; } = [];

    /// <summary>"Importing 34 of 120…" over the running batches; null when none runs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoBatches))]
    public partial string? ActivityText { get; private set; }

    public bool HasNoBatches => Batches.Count == 0;

    /// <summary>A batch that still runs has ended more jobs than before (UI thread).</summary>
    public event Action? Progressed;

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

    /// <summary>An export was enqueued as this batch: its end is news. Any thread.</summary>
    public void ExportStarted(long batchId)
    {
        lock (_lock) _tracked.Add(batchId);
        MarkDirty();
    }

    /// <summary>
    /// Stops listening and reading; completes when the running cancels and dismissals let go of the library, among them the
    /// repeat cancel of a batch that was cancelled while it was still being added.
    /// </summary>
    public Task CloseAsync()
    {
        if (_closingTask is not null) return _closingTask;
        _closed = true;
        _host.Scheduler.StateChanged -= OnStateChanged;
        _host.Scheduler.PauseChanged -= OnPauseChanged;
        _closing.Cancel();
        return _closingTask = FinishAsync();
    }

    // Waits for nothing that needs the UI thread, so it may be awaited from there.
    private async Task FinishAsync()
    {
        await _loop.ConfigureAwait(false);
        while (true)
        {
            Task[] pending;
            lock (_lock)
            {
                pending = [.. _operations.Where(t => !t.IsCompleted), .. _cancelWhenEnqueued.Values.Select(c => c.Task)];
            }

            if (pending.Length == 0) return;
            await Task.WhenAll(pending).ConfigureAwait(false);
        }
    }

    private void OnStateChanged(long id, JobState state, string? detail)
    {
        if (state is JobState.Done or JobState.Failed or JobState.Cancelled)
        {
            lock (_lock)
            {
                if (!_firstLookDone) _ended.Add(id);   // only the first look asks
            }
        }

        MarkDirty();
    }

    private void OnPauseChanged(string type, string? reason) => MarkDirty();

    private void MarkDirty() => Interlocked.Exchange(ref _dirty, 1);

    // ---- the worker

    private async Task RunAsync(CancellationToken ct)
    {
        var first = true;
        while (!ct.IsCancellationRequested)
        {
            // A running export's progress changes without a word from the scheduler.
            if (_exports.Values.Any(e => e.Running && Now() - e.ReadAt >= ExportReadMs)) MarkDirty();
            if (Interlocked.Exchange(ref _dirty, 0) == 1)
            {
                try
                {
                    // The first look lasts until every batch could be read once.
                    if (await RefreshAsync(first, ct).ConfigureAwait(false) && first)
                    {
                        first = false;
                        lock (_lock)
                        {
                            _firstLookDone = true;
                            _ended.Clear();
                        }
                    }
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

    // False when a batch could not be read (it is read again on the next turn; the others are up to date).
    private async Task<bool> RefreshAsync(bool first, CancellationToken ct)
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
        ids.UnionWith(_exports.Keys);

        var changes = new List<Change>();
        var clean = true;
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            if (dismissed.Contains(id))
            {
                _known.Remove(id);
                _exports.Remove(id);
                continue;
            }

            // One batch that cannot be read holds back none of the others: _known changes only along with a change to post.
            try
            {
                if (await ReadBatchAsync(id, first, generation, enqueuing, tracked).ConfigureAwait(false) is { } change) changes.Add(change);
            }
            catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
            {
                Trace.TraceWarning($"Jobs: batch {id} could not be read, trying again: {e.Message}");
                clean = false;
                MarkDirty();
            }
        }

        var running = _known.Values.Where(k => !k.Finished).ToList();
        var activity = running.Count == 0
            ? null
            : string.Format(CultureInfo.CurrentCulture, Strings.StatusImporting, running.Sum(k => k.Done), running.Sum(k => k.Total));
        if (changes.Count == 0 && activity == _postedActivity) return clean;
        _postedActivity = activity;
        _ui.Dispatcher.Post(() => Apply(changes, activity));
        return clean;
    }

    // What to tell the UI about one batch, or null when nothing changed.
    private async Task<Change?> ReadBatchAsync(long id, bool first, int generation, Dictionary<long, int> enqueuing, HashSet<long> tracked)
    {
        if (_exports.TryGetValue(id, out var export)) return await ReadExportAsync(id, export, first, tracked).ConfigureAwait(false);
        var seen = _known.TryGetValue(id, out var known);
        if (seen && known.Finished) return null;
        StoreStepForTests?.Invoke("read", id);
        var (total, done) = await _host.Jobs.CountBatchAsync(id).ConfigureAwait(false);
        if (!seen && total > 0 && await _host.Jobs.FirstOfBatchAsync(id).ConfigureAwait(false) is { Type: ExportJob.JobType } job)
        {
            var target = JsonSerializer.Deserialize(job.Payload, JobJson.Default.ExportJobPayload)?.Target ?? "";
            return await ReadExportAsync(id, new KnownExport(job.Id, target), first, tracked).ConfigureAwait(false);
        }

        var adding = enqueuing.TryGetValue(id, out var expected);
        if (total == 0 && !adding) return _known.Remove(id) ? new Change(id, 0, 0, Removed: true) : null;

        if (adding) total = Math.Max(total, expected);
        var finished = !adding && done == total;
        if (finished)
        {
            // A slice may have been added between the count and here: only a turn without an enqueue can end a batch.
            lock (_lock) finished = generation == _generation;
            if (!finished) MarkDirty();
        }

        var next = new Known(done, total, finished);
        if (seen && known == next) return null;
        var change = new Change(id, done, total);
        if (finished)
        {
            StoreStepForTests?.Invoke("report", id);
            var jobs = await _host.Jobs.ListBatchAsync(id).ConfigureAwait(false);
            var report = ImportReport.FromJobs(jobs);
            bool ran;
            lock (_lock) ran = jobs.Any(j => _ended.Contains(j.Id));
            var deleted = ImportReportText.DeletedWarning(report);
            change = change with
            {
                Report = report,
                Headline = ImportReportText.Headline(report),
                KeptLines = [.. ImportReportText.Originals(report).Where(l => l != deleted)],
                Warning = deleted,
                Problems = Rows(report),
                // What had ended before the panel existed is old news.
                Announce = !first || tracked.Contains(id) || ran,
            };
        }

        _known[id] = next;
        return change;
    }

    // An export is one job; how far it is stands in its rows, which are read at most every ExportReadMs while it runs, and
    // once more when it stopped. One that is set aside is Failed in the store, and not finished here.
    private async Task<Change?> ReadExportAsync(long id, KnownExport known, bool first, HashSet<long> tracked)
    {
        if (known.Finished) return null;
        var job = await _host.Jobs.FirstStatusOfBatchAsync(id).ConfigureAwait(false);
        if (job is null) return _exports.Remove(id) ? new Change(id, 0, 0, Removed: true) : null;
        var setAside = ExportJob.IsSetAside(job);
        var finished = !setAside && job.State is JobState.Done or JobState.Failed or JobState.Cancelled;
        var running = job.State == JobState.Running;
        var (done, total, readAt) = (known.Done, known.Total, known.ReadAt);
        // It may have run and stopped again between two looks: then it has one attempt more.
        var stopped = !running && (known.Running || job.Attempts != known.Attempts);
        if (finished || known.Posted is null || stopped || (running && Now() - readAt >= ExportReadMs))
        {
            StoreStepForTests?.Invoke("progress", id);
            readAt = Now();
            (done, total) = await ExportReports.ProgressAsync(_host.Session.Db, known.JobId, CancellationToken.None).ConfigureAwait(false);
        }

        var state = finished ? null : ExportReportText.State(job, _host.Scheduler.PauseReason(ExportJob.JobType));
        var posted = new ExportChange(known.Target, done, total, state, setAside ? job.LastError : null, job.Attempts);
        ExportResult? result = null;
        if (finished)
        {
            StoreStepForTests?.Invoke("report", id);
            var report = await ExportReports.ReadAsync(_host.Session.Db, known.JobId, CancellationToken.None).ConfigureAwait(false);
            var problems = await ExportReports.ProblemCountAsync(_host.Session.Db, known.JobId, CancellationToken.None).ConfigureAwait(false);
            bool ran;
            lock (_lock) ran = _ended.Contains(known.JobId);
            result = new ExportResult(
                ExportReportText.Headline(job.State, report, job.LastError),
                [.. report.Problems.Select(p => new ReportProblemRow(
                    p.Path.Length == 0 ? Strings.ExportGoneName : NameText.Of(p.Path), ExportReportText.Reason(p.Outcome, p.Detail), false))],
                problems, ExportReportText.Toast(job.State, report, job.LastError), !first || tracked.Contains(id) || ran);
        }

        _exports[id] = known with
        {
            Done = done, Total = total, ReadAt = readAt, Posted = posted, Finished = finished, Running = running, Attempts = job.Attempts,
        };
        return !finished && posted == known.Posted ? null : new Change(id, done, total) { Export = posted, Result = result };
    }

    private void ApplyExport(Change change, List<ExportBatchViewModel> finished, List<(ExportBatchViewModel, string)> setAside)
    {
        var export = change.Export!;
        if (!_byId.TryGetValue(change.BatchId, out var known) || known is not ExportBatchViewModel batch)
        {
            batch = new ExportBatchViewModel(change.BatchId, export.Target, CancelAsync, DismissAsync, OpenFolderAsync, ContinueAsync);
            Add(batch);
        }

        batch.Total = export.Total;
        batch.Done = export.Done;
        batch.StateText = export.State;
        // Set aside now, found so at the first look, or set aside again after a run that was not seen.
        if (export.SetAside is { } reason && (!batch.IsSetAside || batch.Attempts != export.Attempts)) setAside.Add((batch, reason));
        batch.IsSetAside = export.SetAside is not null;
        if (!batch.IsSetAside) WithdrawPausedToast(batch);
        batch.Attempts = export.Attempts;
        if (change.Result is not { } result) return;
        batch.Headline = result.Headline;
        batch.ProblemCount = result.ProblemCount;
        batch.Problems = result.Problems;
        batch.Finished = true;
        if (result.Announce && _announced.Add(change.BatchId))
        {
            batch.Toast = result.Toast;
            finished.Add(batch);
        }
    }

    private void WithdrawPausedToast(ExportBatchViewModel batch)
    {
        if (batch.PausedToast is not { } toast) return;
        (_ui.Toasts as IToastTracker)?.Withdraw(toast);
        batch.PausedToast = null;
    }

    private void Add(BatchViewModel batch)
    {
        _byId[batch.BatchId] = batch;
        var at = 0;
        while (at < Batches.Count && Batches[at].BatchId > batch.BatchId) at++;
        Batches.Insert(at, batch);
    }

    // What still runs (or waits) stands above what has ended; the newest first in each.
    private void RunningFirst()
    {
        var at = 0;
        foreach (var batch in Batches.OrderByDescending(b => b.Running).ThenByDescending(b => b.BatchId).ToList())
        {
            var was = Batches.IndexOf(batch);
            if (was != at) Batches.Move(was, at);
            at++;
        }
    }

    private async Task OpenFolderAsync(string folder)
    {
        if (_closed) return;
        var reveal = Reveal;
        try
        {
            await Task.Run(() => reveal(folder)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Open folder failed for '{folder}': {e.Message}");
            if (!_closed) _ui.Toasts.Show(new ToastMessage(Strings.ToastRevealFailed, []));
        }
    }

    private async Task ClearFinishedAsync()
    {
        foreach (var batch in Batches.Where(b => b.Finished).ToList()) await DismissAsync(batch);
    }

    private IReadOnlyList<ReportProblemRow> Rows(ImportReport report)
    {
        var review = new RelayCommand(() => _rightPane.Open(RightPaneTab.Review));
        return [.. report.Problems.Select(line =>
        {
            var original = ImportReportText.RowOriginal(line.Original);
            var held = line.Kind == nameof(ImportOutcomeKind.HeldForReview);
            var needsReason = line.Reason is not null || original is null || held
                              || line.Kind is nameof(ImportOutcomeKind.Failed) or nameof(ImportOutcomeKind.Skipped);
            var text = string.Join(' ', new[] { needsReason ? ReasonText.For(line.Kind, line.Reason) : null, original }.Where(t => t is not null));
            return new ReportProblemRow(ImportReportText.ProblemName(line.SourcePath), text, held) { Review = held ? review : null };
        })];
    }

    // ---- the UI thread

    private void Apply(List<Change> changes, string? activity)
    {
        if (_closed) return;
        var finished = new List<BatchViewModel>();
        var exported = new List<ExportBatchViewModel>();
        var setAside = new List<(ExportBatchViewModel Batch, string Reason)>();
        var progressed = false;
        foreach (var change in changes)
        {
            lock (_lock)
            {
                if (_dismissed.Contains(change.BatchId)) continue;
            }

            if (change.Removed)
            {
                if (_byId.Remove(change.BatchId, out var gone))
                {
                    Batches.Remove(gone);
                    if (gone is ExportBatchViewModel export) WithdrawPausedToast(export);
                }

                continue;
            }

            if (change.Export is not null)
            {
                ApplyExport(change, exported, setAside);
                continue;
            }

            if (!_byId.TryGetValue(change.BatchId, out var batch))
            {
                batch = new BatchViewModel(change.BatchId, CancelAsync, DismissAsync);
                Add(batch);
            }

            progressed |= change.Report is null && change.Done > batch.Done;
            batch.Total = change.Total;
            batch.Done = change.Done;
            if (change.Report is null) continue;
            batch.Report = change.Report;
            batch.Headline = change.Headline;
            batch.KeptLines = change.KeptLines;
            batch.Warning = change.Warning;
            batch.Problems = change.Problems;
            batch.Finished = true;
            // A batch whose dismissal failed is read again: it was announced already.
            if (change.Announce && _announced.Add(change.BatchId)) finished.Add(batch);
        }

        RunningFirst();
        ActivityText = activity;
        OnPropertyChanged(nameof(HasNoBatches));
        OnPropertyChanged(nameof(HasFinished));
        OnPropertyChanged(nameof(IsRunning));
        if (progressed) Progressed?.Invoke();
        foreach (var batch in finished)
        {
            BatchFinished?.Invoke(batch.BatchId);
            _ui.Toasts.Show(new ToastMessage(ImportReportText.Toast(batch.Report!),
                [new ToastAction(Strings.ToastShowReport, () => ShowReport(batch))]) { IsReport = true });
        }

        foreach (var (batch, reason) in setAside)
        {
            // Not a report: no later one may take its place while the export waits.
            WithdrawPausedToast(batch);
            batch.PausedToast = new ToastMessage(ExportReportText.SetAsideToast(reason, batch.TargetName),
                [new ToastAction(Strings.ToastShowJobs, () => ShowReport(batch))]);
            _ui.Toasts.Show(batch.PausedToast);
        }

        foreach (var batch in exported)
        {
            _ui.Toasts.Show(new ToastMessage(batch.Toast!,
                [new ToastAction(Strings.ExportOpenFolder, () => OpenFolderAsync(batch.Target))]) { IsReport = true });
        }
    }

    private Task ShowReport(BatchViewModel batch)
    {
        if (!_closed)
        {
            _rightPane.Open(RightPaneTab.Jobs);
            batch.IsExpanded = true;
        }

        return Task.CompletedTask;
    }

    // Finished jobs keep their results; queued and running ones are cancelled.
    private Task CancelAsync(long batchId)
    {
        lock (_lock)
        {
            // The slices still to come, too.
            if (_enqueuing.ContainsKey(batchId) && !_cancelWhenEnqueued.ContainsKey(batchId))
                _cancelWhenEnqueued[batchId] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        return Run(() => CancelJobsAsync(batchId), "cancelled");
    }

    private Task ContinueAsync(long batchId) => Run(async () =>
    {
        StoreStepForTests?.Invoke("continue", batchId);
        if (await _host.Jobs.FirstStatusOfBatchAsync(batchId).ConfigureAwait(false) is { } job)
            await _host.ContinueExportAsync(job.Id).ConfigureAwait(false);
        MarkDirty();   // a job that only waits says nothing by itself
    }, "continued");

    // Runs to its end also while the panel closes: a job left queued would be imported at the next open.
    private async Task CancelJobsAsync(long batchId)
    {
        StoreStepForTests?.Invoke("cancel", batchId);
        var jobs = await _host.Jobs.ListBatchAsync(batchId).ConfigureAwait(false);
        // Last first: queued jobs leave the queue before a free slot reaches them.
        for (var i = jobs.Count - 1; i >= 0; i--)
        {
            var unfinished = jobs[i].State is JobState.Queued or JobState.Running;
            if (jobs[i].Type == ExportJob.JobType && (unfinished || ExportJob.IsSetAside(jobs[i])))
                await _host.CancelExportAsync(jobs[i].Id).ConfigureAwait(false);
            else if (unfinished) _host.Scheduler.Cancel(jobs[i].Id);
        }

        MarkDirty();
    }

    private async Task DismissAsync(BatchViewModel batch)
    {
        lock (_lock) _dismissed.Add(batch.BatchId);
        var deleted = false;
        await Run(async () =>
        {
            StoreStepForTests?.Invoke("dismiss", batch.BatchId);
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
            if (batch is ExportBatchViewModel export) WithdrawPausedToast(export);
            OnPropertyChanged(nameof(HasNoBatches));
            OnPropertyChanged(nameof(HasFinished));
            OnPropertyChanged(nameof(IsRunning));
        });
    }

    // Runs library work off the UI thread, remembered so that closing waits for it; a failure is told in a toast.
    private Task Run(Func<Task> work, string what, bool evenWhenClosed = false)
    {
        lock (_lock)
        {
            if (_closed && !evenWhenClosed) return Task.CompletedTask;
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

    private sealed record KnownExport(long JobId, string Target)
    {
        public int Done { get; init; }

        public int Total { get; init; }

        public long ReadAt { get; init; }

        public ExportChange? Posted { get; init; }

        public bool Finished { get; init; }

        public bool Running { get; init; }

        public int Attempts { get; init; }
    }

    // SetAside: why it is, or null. Attempts tells one setting aside from the next.
    private sealed record ExportChange(string Target, int Done, int Total, string? State, string? SetAside, int Attempts);

    private sealed record ExportResult(
        IReadOnlyList<string> Headline, IReadOnlyList<ReportProblemRow> Problems, int ProblemCount, string Toast, bool Announce);

    private sealed record Change(long BatchId, int Done, int Total, bool Removed = false)
    {
        public ExportChange? Export { get; init; }

        public ExportResult? Result { get; init; }

        public ImportReport? Report { get; init; }

        public IReadOnlyList<string> Headline { get; init; } = [];

        public IReadOnlyList<string> KeptLines { get; init; } = [];

        public string? Warning { get; init; }

        public IReadOnlyList<ReportProblemRow> Problems { get; init; } = [];

        public bool Announce { get; init; }
    }

    private sealed class Enqueue(JobsViewModel owner, long batchId) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._lock)
            {
                owner._enqueuing.Remove(batchId);
                owner._generation++;
                if (owner._cancelWhenEnqueued.Remove(batchId, out var waited))
                {
                    // Listed among the operations before the close stops waiting for this enqueue.
                    _ = owner.Run(() => owner.CancelJobsAsync(batchId), "cancelled", evenWhenClosed: true);
                    waited.SetResult();
                }
            }

            owner.MarkDirty();
        }
    }
}
