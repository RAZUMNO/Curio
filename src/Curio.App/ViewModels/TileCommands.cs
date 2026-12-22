using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Undo;
using Curio.Data.Library;
using Curio.Data.Repositories;

namespace Curio.App.ViewModels;

/// <summary>
/// Move to Trash, Restore and Undo of the grid. Each takes the ids selected at the moment it is asked, so nothing that the
/// user did not see selected is touched, whatever happens to the list meanwhile; files already being moved are left out.
/// The files are moved one at a time on a worker, one request after the other. A finished Del is a step of the session's
/// <see cref="UndoHistory"/>; its toast undoes that step and Ctrl+Z (<see cref="UndoAsync()"/>) the newest one. While a Del
/// runs, the earlier offer is held back, and an Undo asked for then undoes the running Del once it finished.
/// <see cref="CloseAsync"/> (the library is closing) stops after the file in hand. Public members are for the UI thread.
/// </summary>
public sealed class TileCommands
{
    private const int ProgressAbove = 100;   // smaller requests are over before the line could be read

    private readonly GridViewModel _grid;
    private readonly LibraryHost _host;
    private readonly UiContext _ui;
    private readonly UndoHistory _history;
    private readonly CancellationTokenSource _closing = new();
    private readonly HashSet<long> _busy = [];
    private readonly RelayCommand _trash;
    private readonly RelayCommand _restore;
    private readonly RelayCommand _undoCommand;
    private Task _work = Task.CompletedTask;
    private Offer? _undo;
    private readonly List<Deletion> _deleting = [];   // the Dels not finished yet, oldest first
    private TrashStep? _held;                         // the last finished Del, not on offer while a newer Del runs
    private bool _closed;

    internal TileCommands(GridViewModel grid, LibraryHost host, UiContext ui, UndoHistory history)
    {
        _grid = grid;
        _host = host;
        _ui = ui;
        _history = history;
        _history.Changed += NotifyCanExecuteChanged;
        _history.Dropped += Forget;
        _trash = new RelayCommand(() => _ = TrashSelectedAsync(), () => CanTrash);
        _restore = new RelayCommand(() => _ = RestoreSelectedAsync(), () => CanRestore);
        _undoCommand = new RelayCommand(() => _ = UndoAsync(), () => CanUndo);
    }

    public ICommand TrashCommand => _trash;

    public ICommand RestoreCommand => _restore;

    public ICommand UndoCommand => _undoCommand;

    /// <summary>True while a Del runs, or while the history holds a step.</summary>
    public bool CanUndo => !_closed && (_deleting.Any(d => !d.Undo) || _history.CanUndo);

    private bool Offered => _undo is { } offer && (_ui.Toasts is not IToastTracker toasts || toasts.IsPending(offer.Toast));

    /// <summary>"Moving 340 of 5,000 to the Trash…" while a large request runs, else null.</summary>
    public string? ActivityText { get; private set; }

    public event Action? ActivityChanged;

    /// <summary>Test seam: called on the worker as a file's move starts.</summary>
    internal Action<long>? Moving { get; set; }

    /// <summary>A Del runs whose undo was not asked for yet: Ctrl+Z means it.</summary>
    internal bool IsDeleting => _deleting.Any(d => !d.Undo);

    /// <summary>True while files are being trashed or restored.</summary>
    internal bool IsWorking => _busy.Count > 0;

    private bool CanTrash => !_closed && !_grid.IsTrashView && _grid.Selection.Count > 0;

    private bool CanRestore => !_closed && _grid.IsTrashView && _grid.Selection.Count > 0;

    public Task TrashSelectedAsync() => CanTrash && !Refused() ? Enqueue(Take(_grid.SelectedIds()), toTrash: true, new Result()) : Task.CompletedTask;

    public Task RestoreSelectedAsync() => CanRestore && !Refused() ? Enqueue(Take(_grid.SelectedIds()), toTrash: false, new Result()) : Task.CompletedTask;

    // Moving to or from the Trash moves the file: without the files folder nothing is taken, asked or offered.
    private bool Refused()
    {
        if (_host.Session.FilesRootAvailable) return false;
        Toast(Strings.ToastFilesUnavailable);
        return true;
    }

    /// <summary>
    /// Undoes the newest step of the session. While a Del still runs it is that one (the newest not asked for yet) that is
    /// undone, as soon as it finished.
    /// </summary>
    public Task UndoAsync()
    {
        if (!CanUndo) return Task.CompletedTask;
        if (_deleting.LastOrDefault(d => !d.Undo) is not { } running) return UndoAsync(_history.Newest!);
        running.Undo = true;
        NotifyCanExecuteChanged();
        return running.Completion;
    }

    /// <summary>Undoes this step of the history, if it is still there (a toast's Undo).</summary>
    internal async Task UndoAsync(IUndoStep step)
    {
        await UndoReport.RunAsync(_history, step, _ui.Toasts);
        // A Del that stopped is offered again now that its step is back; the grid's reading is only waited for after.
        var reading = Task.CompletedTask;
        if (step is TrashStep trash)
        {
            (reading, trash.Reading) = (trash.Reading, Task.CompletedTask);
            if (trash.Reoffer)
            {
                trash.Reoffer = false;
                if (!_closed) OfferUndo(trash);
            }
        }

        await reading;
        // Trash steps read the grid themselves; tag changes are followed where they are shown.
        if (!_closed && step.Kind is UndoKinds.Archived or UndoKinds.Unarchived) _grid.RefreshIfUndisturbed();
    }

    /// <summary>Stops after the file in hand, withdraws the Undo and completes when the library is let go.</summary>
    internal Task CloseAsync()
    {
        if (_closed) return _work;
        _closed = true;
        _closing.Cancel();
        Withdraw();
        Say(null);
        return _work;
    }

    internal void NotifyCanExecuteChanged()
    {
        _trash.NotifyCanExecuteChanged();
        _restore.NotifyCanExecuteChanged();
        _undoCommand.NotifyCanExecuteChanged();
    }

    // What TrashStep.UndoAsync does: the restore, after whatever moves before it.
    private async Task<UndoResult> RestoreStepAsync(TrashStep step, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_closed) throw new OperationCanceledException();
        if (Refused())
        {
            step.Reoffer = true;   // a toast that was clicked goes: the offer stays, for when the folder is back
            throw new UndoNotDoneException();
        }

        if (_undo?.Step == step) Withdraw();
        var result = new Result { Undoing = step };
        await Enqueue(step.Ids, toTrash: false, result);
        step.Reading = result.Reading;
        // What could not be restored stays in the step.
        if (result.Busy || result.Unavailable || result.Failed > 0) throw new UndoNotDoneException();
        if (result.Done.Count == 0 && result.Gone.Count == 0 && result.AlreadyThere.Count > 0 && !_closed)
            Toast(result.AlreadyThere.Count == 1 ? Strings.UndoAlreadyBackOne : Strings.UndoAlreadyBackMany);
        return new UndoResult(result.Done.Count, result.Gone.Count);
    }

    private long[] Take(IReadOnlyList<long> selected) => [.. selected.Where(id => !_busy.Contains(id))];

    private Task Enqueue(long[] ids, bool toTrash, Result result)
    {
        if (ids.Length == 0) return Task.CompletedTask;
        _busy.UnionWith(ids);
        Deletion? deletion = null;
        if (toTrash)
        {
            // "Undo" must not mean the Del before this one.
            if (_undo is { } offer) _held = Offered ? offer.Step : null;
            Withdraw();
            deletion = new Deletion();
            _deleting.Add(deletion);
        }

        var work = MoveAfterAsync(_work, ids, toTrash, result);
        _work = work;
        var completion = CompleteAsync(work, ids, toTrash, deletion);
        if (deletion is not null) deletion.Completion = completion;
        NotifyCanExecuteChanged();
        return completion;
    }

    // Never throws. The library work only, so CloseAsync's wait for it needs no UI. A running undo also waits for Show,
    // posted to the UI, and closing waits for that undo: closing is awaited, never blocked on, so the UI can run it.
    private async Task<Result> MoveAfterAsync(Task previous, long[] ids, bool toTrash, Result result)
    {
        await previous.ConfigureAwait(false);
        var ct = _closing.Token;
        return await Task.Run(() => MoveAsync(ids, toTrash, result, ct), CancellationToken.None).ConfigureAwait(false);
    }

    private async Task<Result> MoveAsync(long[] ids, bool toTrash, Result result, CancellationToken ct)
    {
        var step = Math.Max(1, ids.Length / 100);
        for (var i = 0; i < ids.Length; i++)
        {
            if (ct.IsCancellationRequested) break;
            var id = ids[i];
            if (ids.Length > ProgressAbove && i % step == 0) Progress(toTrash, i, ids.Length);
            Moving?.Invoke(id);
            try
            {
                // Already where it should go: its tile leaves, but it is not this request's doing.
                var status = StatusOf(id);
                if (status is null && result.Undoing is not null)
                {
                    result.Gone.Add(id);   // purged since
                    continue;
                }

                if (status is not null && status == "trashed" == toTrash)
                {
                    result.AlreadyThere.Add(id);
                    continue;
                }

                await (toTrash ? _host.Trash.TrashAsync(id) : _host.Trash.RestoreAsync(id)).ConfigureAwait(false);
                result.Done.Add(id);
            }
            catch (LibraryBusyException)
            {
                result.Busy = true;
                break;
            }
            catch (FilesRootUnavailableException)
            {
                result.Unavailable = true;
                break;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"{(toTrash ? "Trash" : "Restore")}: file {id} failed: {e.Message}");
                // The database is the truth: when it changed, only the file step failed and start-up repair finishes it.
                if (StatusAfterFailure(id) is { } status && status == "trashed" == toTrash) result.Done.Add(id);
                else
                {
                    result.Failed++;
                    result.FirstError ??= e.Message;
                }
            }
        }

        return result;
    }

    private void Progress(bool toTrash, int done, int total)
    {
        var text = string.Format(CultureInfo.CurrentCulture, toTrash ? Strings.StatusTrashing : Strings.StatusRestoring, done, total);
        _ui.Dispatcher.Post(() =>
        {
            if (!_closed) Say(text);
        });
    }

    private void Say(string? text)
    {
        if (text == ActivityText) return;
        ActivityText = text;
        ActivityChanged?.Invoke();
    }

    private string? StatusOf(long id)
    {
        using var c = _host.Session.Db.OpenReader();
        return FilesRepository.GetById(c, null, id)?.Status;
    }

    private string? StatusAfterFailure(long id)
    {
        try
        {
            return StatusOf(id);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The status of file {id} could not be read: {e.Message}");
            return null;
        }
    }

    private async Task CompleteAsync(Task<Result> work, long[] ids, bool toTrash, Deletion? deletion)
    {
        var result = await work.ConfigureAwait(false);
        var shown = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Dispatcher.Post(() =>
        {
            try
            {
                shown.SetResult(Show(result, ids, toTrash, deletion));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                shown.SetException(e);
            }
        });
        var reading = await shown.Task.ConfigureAwait(false);
        // An undo does not wait for the grid here: its step must be back in the history first (see UndoAsync).
        if (result.Undoing is not null) result.Reading = reading;
        else await reading.ConfigureAwait(false);
    }

    // UI thread. Returns what it started, if anything: a reading of the grid, an Undo asked for while the Del ran.
    private Task Show(Result result, long[] ids, bool toTrash, Deletion? deletion)
    {
        var undo = result.Undoing is not null;
        if (deletion is not null) _deleting.Remove(deletion);
        _busy.ExceptWith(ids);
        Say(null);
        if (_closed) return Task.CompletedTask;
        List<long> moved = [.. result.Done, .. result.AlreadyThere];
        _grid.Moved(moved, toTrash);
        var reading = Task.CompletedTask;
        if (moved.Count > 0)
        {
            // Files that left the view lose their tiles; files that now belong in it are read.
            if (!undo && toTrash != _grid.IsTrashView) RemoveAndRefocus(moved, toTrash, result.Failed > 0 || result.Busy || result.Unavailable);
            else reading = _grid.RefreshAsync();
        }

        if (deletion is not null) reading = Task.WhenAll(reading, Settle([.. result.Done], deletion.Undo));
        if (result.Failed > 0)
        {
            Toast(toTrash ? Plural(result.Failed, Strings.ToastTrashFailedOne, Strings.ToastTrashFailedMany)
                : !undo ? Plural(result.Failed, Strings.ToastNotRestoredOne, Strings.ToastNotRestoredMany)
                : result.Failed == 1 ? string.Format(CultureInfo.CurrentCulture, Strings.UndoNotRestoredOne, result.FirstError)
                : string.Format(CultureInfo.CurrentCulture, Strings.UndoNotRestoredMany, result.Failed, result.FirstError));
        }

        if (result.Busy) Toast(Strings.ToastLibraryBusy);
        if (result.Unavailable) Toast(Strings.ToastFilesUnavailable);
        // An Undo that could not run is offered again for what is still in the Trash.
        if (result.Undoing is { } undone)
        {
            undone.Ids = [.. ids.Where(id => !moved.Contains(id) && !result.Gone.Contains(id))];
            if (result.Busy || result.Unavailable) undone.Reoffer = true;
            // An undo that did not finish reports nothing itself: the purged files have left its step, so say it here.
            if ((result.Busy || result.Unavailable || result.Failed > 0) && result.Gone.Count > 0)
                Toast(Plural(result.Gone.Count, Strings.UndoGoneFileOne, Strings.UndoGoneFileMany));
        }

        NotifyCanExecuteChanged();
        return reading;
    }

    // A Del ended: undo it (asked for while it ran) or offer it; one that moved nothing puts the earlier offer back.
    private Task Settle(long[] done, bool undoAsked)
    {
        if (done.Length > 0)
        {
            _held = null;
            var step = new TrashStep(this, done);
            _history.Push(step);
            if (undoAsked) return UndoAsync(step);
            OfferUndo(step);
        }
        else if (_deleting.Count == 0 && _held is { } held)
        {
            _held = null;
            OfferUndo(held);
        }

        return Task.CompletedTask;
    }

    private void RemoveAndRefocus(List<long> moved, bool toTrash, bool someStayed)
    {
        var gone = moved.ToHashSet();
        var first = 0;
        while (first < _grid.Items.Count && !gone.Contains(_grid.Items.IdAt(first))) first++;
        if (first == _grid.Items.Count) return;   // none of them is shown here
        if (toTrash) _grid.RemoveTrashed(gone);
        else _grid.RemoveRestored(gone);
        // Focus only, never the selection: a second Del must not take the next file.
        // What could not be moved stays selected, and the focused tile may be among those gone: focus the first that stayed.
        if (_grid.Items.Count == 0) return;
        if (_grid.Selection.Count == 0) _grid.RequestFocus(Math.Min(first, _grid.Items.Count - 1));
        else if (someStayed) _grid.RequestFocus(_grid.Selection.SelectedIndex);
    }

    private void OfferUndo(TrashStep step)
    {
        // Never for a step that is out of the history (undone, running, dropped): its click would do nothing.
        if (step.Ids.Length == 0 || !_history.Contains(step)) return;
        if (_deleting.Count > 0)
        {
            _held = step;   // a newer Del runs: offered only if that one moves nothing
            return;
        }

        Withdraw();
        var toast = new ToastMessage(Plural(step.Ids.Length, Strings.ToastTrashedOne, Strings.ToastTrashedMany),
            [new ToastAction(Strings.ToastUndo, () => UndoAsync(step))]);
        _undo = new Offer(toast, step);
        _ui.Toasts.Show(toast);
    }

    private void Withdraw()
    {
        var offer = _undo;
        _undo = null;
        if (offer is not null) (_ui.Toasts as IToastTracker)?.Withdraw(offer.Toast);
    }

    private void Forget(IUndoStep step)
    {
        if (_held == step) _held = null;
        if (_undo?.Step == step) Withdraw();
    }

    private void Toast(string text) => _ui.Toasts.Show(new ToastMessage(text, []));

    private static string Plural(int count, string one, string many) =>
        count == 1 ? one : string.Format(CultureInfo.CurrentCulture, many, count);

    private sealed record Offer(ToastMessage Toast, TrashStep Step);

    /// <summary>One Del: the files it trashed, less those an undo that did not finish has restored.</summary>
    private sealed class TrashStep(TileCommands commands, long[] ids) : IUndoStep
    {
        public long[] Ids { get; set; } = ids;

        /// <summary>An undo stopped before the end: offer it again once the step is back.</summary>
        public bool Reoffer { get; set; }

        /// <summary>The grid's reading that the last undo started.</summary>
        public Task Reading { get; set; } = Task.CompletedTask;

        public string Kind => UndoKinds.Trash;

        public int Files => Ids.Length;

        public long Bytes => sizeof(long) * (long)Ids.Length;

        public Task<UndoResult> UndoAsync(IProgress<int>? progress, CancellationToken ct) => commands.RestoreStepAsync(this, ct);
    }

    private sealed class Deletion
    {
        public bool Undo { get; set; }

        public Task Completion { get; set; } = Task.CompletedTask;
    }

    private sealed class Result
    {
        public List<long> Done { get; } = [];
        public List<long> AlreadyThere { get; } = [];
        public HashSet<long> Gone { get; } = [];

        /// <summary>The Del being undone; null for any other move.</summary>
        public TrashStep? Undoing { get; init; }
        public int Failed { get; set; }

        /// <summary>Why the first of the <see cref="Failed"/> files did.</summary>
        public string? FirstError { get; set; }

        /// <summary>An undo's reading of the grid, not yet waited for.</summary>
        public Task Reading { get; set; } = Task.CompletedTask;
        public bool Busy { get; set; }

        /// <summary>The files folder went: the request stopped there.</summary>
        public bool Unavailable { get; set; }
    }
}
