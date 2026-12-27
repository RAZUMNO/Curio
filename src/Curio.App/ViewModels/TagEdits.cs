using System.Diagnostics;
using System.Globalization;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Tags;
using Curio.Core.Undo;
using Curio.Data.Tags;

namespace Curio.App.ViewModels;

/// <summary>An edit ended, whatever came of it.</summary>
/// <param name="Files">The files it was asked for, as they were at the key press.</param>
/// <param name="Kind">One of <see cref="UndoKinds"/>.</param>
/// <param name="Result">What was done; nothing and cancelled when the user declined or it failed altogether.</param>
public sealed record EditDone(IReadOnlyList<long> Files, string Kind, EditResult Result);

/// <summary>
/// The app's edits of files through <see cref="TagService"/> (spec §6.3, §6.5): tags, rating and archive. Edits run one
/// after the other in the order they were asked, each on the files selected when it was asked. A step too large to keep is
/// asked about first; a finished edit is a step of the session's <see cref="UndoHistory"/> and, when it changed several
/// files, or archived, says so with Undo. <see cref="CloseAsync"/> (the library is closing) cancels what runs and waits for it.
/// Public members are for the UI thread.
/// </summary>
public sealed class TagEdits
{
    /// <summary>Above this many (file, tag) pairs the title row shows how far an edit is.</summary>
    internal const int ProgressAbove = 5_000;

    private const int BytesPerPair = 32;

    private readonly LibraryHost _host;
    private readonly UiContext _ui;
    private readonly UndoHistory _undo;
    private readonly CancellationTokenSource _closing = new();   // never disposed: a late cancel still links to it
    private readonly List<Job> _jobs = [];                       // asked for and not finished, oldest first
    private Task _work = Task.CompletedTask;                     // the library work only, without the UI
    private bool _closed;

    public TagEdits(LibraryHost host, UiContext ui, UndoHistory undo)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(undo);
        _host = host;
        _ui = ui;
        _undo = undo;
        UndoStep = step => UndoReport.RunAsync(undo, step, ui.Toasts);
    }

    /// <summary>What a toast's Undo and Ctrl+Z during an edit do with its step (the page adds the grid's part).</summary>
    internal Func<IUndoStep, Task> UndoStep { get; set; }

    /// <summary>Test seam: called on a worker after each transaction of a large edit, with the files done.</summary>
    internal Action<int>? Progressed { get; set; }

    /// <summary>"Tagging 12,000 of 40,000 files" while a large edit runs, else null.</summary>
    public string? ActivityText { get; private set; }

    public event Action? ActivityChanged;

    /// <summary>A large edit runs, which <see cref="Cancel"/> stops half way.</summary>
    public bool CanCancel => !_closed && _jobs.Exists(j => j.Large);

    public event Action<EditDone>? Done;

    /// <summary>True while an edit was asked for and has not ended.</summary>
    internal bool IsWorking => _jobs.Count > 0;

    public Task AddAsync(IReadOnlyList<long> files, IReadOnlyList<TagRequest> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        TagRequest[] wanted = [.. tags];
        return RunAsync(UndoKinds.TagsAdded, files, wanted.Length, (ids, progress, ct) => _host.Tags.AddAsync(ids, wanted, progress, ct));
    }

    public Task RemoveAsync(IReadOnlyList<long> files, IReadOnlyList<long> shownTags)
    {
        ArgumentNullException.ThrowIfNull(shownTags);
        long[] shown = [.. shownTags];
        return RunAsync(UndoKinds.TagsRemoved, files, shown.Length, (ids, progress, ct) => _host.Tags.RemoveAsync(ids, shown, progress, ct));
    }

    public Task RateAsync(IReadOnlyList<long> files, FileRating? rating) =>
        RunAsync(UndoKinds.Rating, files, 1, (ids, progress, ct) => _host.Tags.SetRatingAsync(ids, rating, progress, ct));

    public Task ArchiveAsync(IReadOnlyList<long> files, bool archived) =>
        RunAsync(archived ? UndoKinds.Archived : UndoKinds.Unarchived, files, 1,
            (ids, progress, ct) => _host.Tags.SetArchivedAsync(ids, archived, progress, ct));

    /// <summary>Stops the large edit that the title row shows; what it did stays.</summary>
    public void Cancel() => _jobs.FirstOrDefault(j => j.Large)?.Cancel.Cancel();

    /// <summary>
    /// Ctrl+Z while an edit runs: the newest one not asked for yet is undone as soon as it ends, and the title row says so.
    /// False when none runs, or when the history has a step newer than it (a Del that finished meanwhile): that one is the
    /// newest. True without doing anything when every running edit is to be undone already, or the newest is too large to
    /// keep: an older step is never what the user meant.
    /// </summary>
    internal bool UndoRunning()
    {
        if (_jobs.Count == 0) return false;
        var job = _jobs.LastOrDefault(j => !j.UndoAsked) ?? _jobs[0];
        if (NewerStep(job)) return false;
        if (job.Keepable && !job.UndoAsked)
        {
            job.UndoAsked = true;
            Say();
        }

        return true;
    }

    // Whether the newest step came after the edit was asked for. Those of edits asked before it did not, whenever they end.
    private bool NewerStep(Job job) =>
        _undo.Newest is { } newest && _undo.NewestOrder > job.AskedAt && !job.Older.Contains(newest);

    /// <summary>The library is closing: cancels what runs, and completes when it let go of the library.</summary>
    public Task CloseAsync()
    {
        if (!_closed)
        {
            _closed = true;
            _closing.Cancel();
            _undo.WithdrawOffer();
            Say();
        }

        return _work;
    }

    private async Task RunAsync(string kind, IReadOnlyList<long> files, int pairsPerFile,
        Func<long[], IProgress<int>, CancellationToken, Task<EditResult>> edit)
    {
        ArgumentNullException.ThrowIfNull(files);
        long[] ids = [.. files];   // the selection as it is now
        if (_closed || ids.Length == 0 || pairsPerFile == 0) return;
        var pairs = (long)ids.Length * pairsPerFile;
        if (!_undo.Fits(pairs * BytesPerPair))
        {
            var go = await _ui.Dialogs.ConfirmAsync(Strings.TagsUndoTooLargeTitle, Strings.TagsUndoTooLargeMessage,
                Strings.TagsUndoTooLargeContinue, cancelByDefault: true, danger: true);
            if (_closed) return;
            if (!go)
            {
                Done?.Invoke(new EditDone(ids, kind, new EditResult(0, true, null)));
                return;
            }
        }

        var job = new Job(kind, ids.Length, pairs > ProgressAbove, _undo.Fits(pairs * BytesPerPair), _undo.Pushed,
            CancellationTokenSource.CreateLinkedTokenSource(_closing.Token));
        _jobs.Add(job);
        Say();
        var work = WorkAsync(_work, job, ids, edit);
        _work = work;
        var (result, error) = await work.ConfigureAwait(false);
        var finished = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Dispatcher.Post(() =>
        {
            try
            {
                finished.SetResult(Finish(job, ids, result, error));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                finished.SetException(e);
            }
        });
        await await finished.Task.ConfigureAwait(false);
    }

    // Never throws.
    private async Task<(EditResult Result, Exception? Error)> WorkAsync(Task previous, Job job, long[] ids,
        Func<long[], IProgress<int>, CancellationToken, Task<EditResult>> edit)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        try
        {
            var result = await edit(ids, new Report(this, job), job.Cancel.Token).ConfigureAwait(false);
            return (result, result.Error);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (e is not OperationCanceledException) Trace.TraceWarning($"An edit ({job.Kind}) failed: {e}");
            return (new EditResult(0, e is OperationCanceledException, null), e is OperationCanceledException ? null : e);
        }
    }

    // UI thread. Returns the undo it started, if Ctrl+Z asked for one while the edit ran.
    private Task Finish(Job job, long[] ids, EditResult result, Exception? error)
    {
        _jobs.Remove(job);
        job.Cancel.Dispose();
        if (_closed) return Task.CompletedTask;
        Say();
        var step = result.Undo;
        if (step is not null)
        {
            foreach (var later in _jobs) later.Older.Add(step);   // before the push: its handlers may ask
            _undo.Push(step);
        }

        var undoing = Task.CompletedTask;
        if (job.UndoAsked && step is not null && _undo.Contains(step))
            undoing = error is null ? UndoStep(step) : UndoFailedAsync(job.Kind, result, error);
        else Tell(job.Kind, result, error);
        Done?.Invoke(new EditDone(ids, job.Kind, result));
        return undoing;
    }

    // The user asked for the undo before knowing of the failure: both are said.
    private async Task UndoFailedAsync(string kind, EditResult result, Exception error)
    {
        var step = result.Undo!;
        await UndoStep(step);
        if (_closed) return;
        if (_undo.Contains(step)) Tell(kind, result, error);   // the undo did not work: its Undo is offered
        else _ui.Toasts.Show(new ToastMessage(string.Format(CultureInfo.CurrentCulture, Strings.TagsEditFailedUndone, error.Message), []));
    }

    private void Tell(string kind, EditResult result, Exception? error)
    {
        var culture = CultureInfo.CurrentCulture;
        string text;
        if (error is not null)
        {
            text = string.Format(culture, result.Undo is null ? Strings.TagsEditFailed : Strings.TagsEditPartly, error.Message);
        }
        else if (result.Cancelled)
        {
            text = result.Changed == 0 ? Strings.TagsStoppedNone
                : result.Changed == 1 ? Strings.TagsStoppedOne
                : string.Format(culture, Strings.TagsStoppedMany, result.Changed);
        }
        else
        {
            var archive = kind is UndoKinds.Archived or UndoKinds.Unarchived;
            // One file's tags and rating show in the panel; Ctrl+Z undoes. An archived file is gone from the Inbox: say it.
            if (result.Changed == 0 || (result.Changed == 1 && !archive)) return;
            var (one, many) = kind switch
            {
                UndoKinds.TagsAdded => ("", Strings.TagsAddedMany),
                UndoKinds.TagsRemoved => ("", Strings.TagsRemovedMany),
                UndoKinds.Rating => ("", Strings.RatingSetMany),
                UndoKinds.Archived => (Strings.TagsArchivedOne, Strings.TagsArchivedMany),
                _ => (Strings.TagsUnarchivedOne, Strings.TagsUnarchivedMany),
            };
            text = result.Changed == 1 ? one : string.Format(culture, many, result.Changed);
        }

        if (result.Undo is { } step) _undo.Offer(step, text, _ui.Toasts, () => UndoStep(step));
        else _ui.Toasts.Show(new ToastMessage(text, []));
    }

    // The title row follows the oldest large edit: the one that runs. An edit to be undone is said too, large or not.
    private void Say()
    {
        var job = _closed ? null : _jobs.FirstOrDefault(j => j.Large);
        var progress = job is null ? null : string.Format(CultureInfo.CurrentCulture, job.Kind switch
        {
            UndoKinds.TagsAdded => Strings.TagsProgressAdding,
            UndoKinds.TagsRemoved => Strings.TagsProgressRemoving,
            UndoKinds.Rating => Strings.RatingProgress,
            UndoKinds.Archived => Strings.TagsProgressArchiving,
            _ => Strings.TagsProgressUnarchiving,
        }, job.Done, job.Files);
        var marked = _closed ? null : job is { UndoAsked: true } ? job : _jobs.FirstOrDefault(j => j.UndoAsked);
        // "This step" is the one whose progress shows; another one marked for undo is named.
        var text = marked is null ? progress
            : progress is null ? Strings.TagsUndoWhenDone
            : string.Format(CultureInfo.CurrentCulture, marked == job ? Strings.TagsUndoWhenDoneAfter : marked.Kind switch
            {
                UndoKinds.TagsAdded => Strings.TagsUndoMarkedAdding,
                UndoKinds.TagsRemoved => Strings.TagsUndoMarkedRemoving,
                UndoKinds.Rating => Strings.TagsUndoMarkedRating,
                UndoKinds.Archived => Strings.TagsUndoMarkedArchiving,
                _ => Strings.TagsUndoMarkedUnarchiving,
            }, progress);
        if (text == ActivityText) return;
        ActivityText = text;
        ActivityChanged?.Invoke();
    }

    private sealed class Job(string kind, int files, bool large, bool keepable, long askedAt, CancellationTokenSource cancel)
    {
        public string Kind { get; } = kind;
        public int Files { get; } = files;
        public bool Large { get; } = large;
        public bool Keepable { get; } = keepable;                 // small enough to be a step of the history
        public long AskedAt { get; } = askedAt;                   // UndoHistory.Pushed when it was asked for
        public HashSet<IUndoStep> Older { get; } = [];            // steps of edits asked before, pushed since
        public CancellationTokenSource Cancel { get; } = cancel;
        public int Done { get; set; }
        public bool UndoAsked { get; set; }
    }

    // Not Progress<T>: the test seam must run on the worker, between two transactions.
    private sealed class Report(TagEdits edits, Job job) : IProgress<int>
    {
        void IProgress<int>.Report(int value)
        {
            if (!job.Large) return;
            edits.Progressed?.Invoke(value);
            edits._ui.Dispatcher.Post(() =>
            {
                if (edits._closed || !edits._jobs.Contains(job)) return;
                job.Done = value;
                edits.Say();
            });
        }
    }
}
