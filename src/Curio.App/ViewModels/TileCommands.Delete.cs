using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;

namespace Curio.App.ViewModels;

/// <summary>
/// "Delete permanently" and "Empty Trash". Both ask first, about the files listed then: only those are deleted, never one
/// that was trashed, restored or taken by another request since. A batch at a time, in the queue of the moves. What is
/// deleted leaves the Undo of the Del that trashed it.
/// </summary>
public sealed partial class TileCommands
{
    private readonly RelayCommand _delete;
    private readonly RelayCommand _empty;
    private Task _reading = Task.CompletedTask;
    private bool _asking;   // a delete reads or asks: another press does nothing

    public ICommand DeleteForeverCommand => _delete;

    public ICommand EmptyTrashCommand => _empty;

    /// <summary>Files deleted per transaction (tests set it smaller).</summary>
    internal int DeleteBatchSize { get; set; } = 200;

    private bool CanDelete => !_closed && _grid.IsTrashView && _grid.Selection.Count > 0;

    // A search that finds nothing leaves it on: the Trash is more than what is shown.
    private bool CanEmpty => !_closed && _grid.IsTrashView && !(_grid.FoundNothing && _grid.EmptyReason == EmptyReason.TrashEmpty);

    public Task DeleteSelectedAsync() => CanDelete ? AskAndDeleteAsync(Take(_grid.SelectedIds())) : Task.CompletedTask;

    public Task EmptyTrashAsync() => !_closed && _grid.IsTrashView ? AskAndDeleteAsync(null) : Task.CompletedTask;

    // ids: the selection; null: the whole Trash.
    private async Task AskAndDeleteAsync(long[]? ids)
    {
        if (_asking || Refused()) return;
        TrashedFile[] files;
        _asking = true;
        try
        {
            var reading = Task.Run(() => _host.Trash.List(ids));
            _reading = reading;
            files = Free(await reading);
            if (_closed) return;
            if (files.Length == 0)
            {
                Toast(ids is null ? Strings.EmptyTrash : Strings.ToastDeleteNothing);
                return;
            }

            if (!await AskAsync(files, everything: ids is null) || _closed) return;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Delete: the Trash could not be asked about: {e.Message}");
            if (!_closed) Toast(string.Format(CultureInfo.CurrentCulture, Strings.ToastDeleteFailed, e.Message));
            return;
        }
        finally
        {
            _asking = false;
        }

        files = Free(files);   // some may be on their way since the question was shown
        if (files.Length == 0)
        {
            Toast(ids is null ? Strings.EmptyTrash : Strings.ToastDeleteNothing);
            return;
        }

        long[] taken = [.. files.Select(f => f.Id)];
        _busy.UnionWith(taken);
        var work = DeleteAfterAsync(_work, files);
        _work = work;
        NotifyCanExecuteChanged();
        ShowDeleted(await work, taken);
    }

    private TrashedFile[] Free(IEnumerable<TrashedFile> files) => [.. files.Where(f => !_busy.Contains(f.Id))];

    private Task<bool> AskAsync(TrashedFile[] files, bool everything)
    {
        var size = InspectorViewModel.Size(files.Sum(f => f.Size));
        var message = files.Length == 1
            ? string.Format(CultureInfo.CurrentCulture, Strings.DeleteForeverOne, size)
            : string.Format(CultureInfo.CurrentCulture, Strings.DeleteForeverMany, files.Length, size);
        if (everything && _grid.IsFiltered && files.Length > _grid.Items.Count) message += " " + Strings.EmptyTrashHidden;
        return _ui.Dialogs.ConfirmAsync(everything ? Strings.EmptyTrashTitle : Strings.DeleteForeverTitle, message,
            everything ? Strings.GridEmptyTrash : Strings.GridDeleteForever, cancelByDefault: true, danger: true);
    }

    // Never throws, as MoveAfterAsync.
    private async Task<Removal> DeleteAfterAsync(Task previous, TrashedFile[] files)
    {
        await previous.ConfigureAwait(false);
        var ct = _closing.Token;
        return await Task.Run(() => RemoveAsync(files, ct), CancellationToken.None).ConfigureAwait(false);
    }

    private async Task<Removal> RemoveAsync(TrashedFile[] files, CancellationToken ct)
    {
        var removal = new Removal();
        var size = Math.Max(1, DeleteBatchSize);
        // Closing stops between batches; the one in hand is finished.
        for (var i = 0; i < files.Length && !ct.IsCancellationRequested; i += size)
        {
            if (files.Length > ProgressAbove) Progress(Strings.StatusDeleting, i, files.Length);
            var batch = files[i..Math.Min(i + size, files.Length)];
            try
            {
                var done = await _host.Trash.DeleteAsync(batch, CancellationToken.None).ConfigureAwait(false);
                removal.Deleted.AddRange(done.Deleted);
                removal.Missing += done.Missing.Count;
                removal.Left += done.Left;
                removal.Freed += done.FreedBytes;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Delete failed: {e.Message}");
                removal.Error = e;
                // It may have failed after the commit: what has no row is deleted.
                removal.Deleted.AddRange(WithoutRow(batch));
                break;
            }
        }

        return removal;
    }

    private List<long> WithoutRow(TrashedFile[] batch)
    {
        try
        {
            using var c = _host.Session.Db.OpenReader();
            return [.. batch.Where(f => FilesRepository.GetById(c, null, f.Id) is null).Select(f => f.Id)];
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Delete: the rows could not be read: {e.Message}");
            return [];
        }
    }

    // UI thread.
    private void ShowDeleted(Removal removal, long[] taken)
    {
        _busy.ExceptWith(taken);
        Say(null);
        if (_closed) return;
        if (removal.Deleted.Count > 0)
        {
            _grid.Deleted(removal.Deleted);
            _grid.RemoveAndRefocus([.. removal.Deleted], _grid.RemoveRestored, someStayed: _grid.Selection.Count > 0);
            ForgetUndo([.. removal.Deleted]);
        }

        Toast(Report(removal));
        NotifyCanExecuteChanged();
    }

    // What is gone cannot be restored: it leaves the Dels of the history. A step whose undo was asked for already is not
    // among them, and finds its files gone by itself.
    private void ForgetUndo(HashSet<long> deleted)
    {
        foreach (var step in _history.Steps.OfType<TrashStep>())
        {
            long[] left = [.. step.Ids.Where(id => !deleted.Contains(id))];
            if (left.Length == step.Ids.Length) continue;
            step.Ids = left;
            if (left.Length == 0) _history.Remove(step);
            else if (_history.Offered == step) OfferUndo(step);   // with the new number
        }
    }

    private static string Report(Removal removal)
    {
        var sentences = new List<string>();
        var deleted = removal.Deleted.Count;
        if (deleted > 0)
        {
            var freed = InspectorViewModel.Size(removal.Freed);
            sentences.Add(deleted == 1
                ? string.Format(CultureInfo.CurrentCulture, Strings.ToastDeletedOne, freed)
                : string.Format(CultureInfo.CurrentCulture, Strings.ToastDeletedMany, deleted, freed));
        }

        if (removal.Left > 0) sentences.Add(Plural(removal.Left, Strings.ToastDeleteLeftOne, Strings.ToastDeleteLeftMany));
        if (removal.Missing > 0) sentences.Add(Plural(removal.Missing, Strings.ToastDeleteMissingOne, Strings.ToastDeleteMissingMany));
        if (removal.Error is { } error)
        {
            sentences.Add(error switch
            {
                LibraryBusyException => Strings.ToastLibraryBusy,
                RestorePendingException => Strings.ToastDeleteRestorePending,
                // That one says that nothing was changed.
                FilesRootUnavailableException when deleted == 0 => Strings.ToastFilesUnavailable,
                _ => string.Format(CultureInfo.CurrentCulture, Strings.ToastDeleteFailed, error.Message),
            });
        }

        return sentences.Count > 0 ? string.Join(' ', sentences) : Strings.ToastDeleteNothing;
    }

    private sealed class Removal
    {
        public List<long> Deleted { get; } = [];
        public int Missing { get; set; }
        public int Left { get; set; }
        public long Freed { get; set; }

        /// <summary>Why the request stopped before the end.</summary>
        public Exception? Error { get; set; }
    }
}
