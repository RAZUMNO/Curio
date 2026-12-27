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

    /// <summary>Test seam: the latest reading of the Trash for a question.</summary>
    internal Task Reading => _reading;

    /// <summary>Test seam: called on the worker before the Trash is read.</summary>
    internal Action? Listing { get; set; }

    private bool CanDelete => !_closed && _grid.IsTrashView && _grid.Selection.Count > 0;

    // A search that finds nothing leaves it on: the Trash is more than what is shown.
    private bool CanEmpty => !_closed && _grid.IsTrashView && !(_grid.FoundNothing && _grid.EmptyReason == EmptyReason.TrashEmpty);

    public Task DeleteSelectedAsync() => CanDelete ? AskAndDeleteAsync(Take(_grid.SelectedIds())) : Task.CompletedTask;

    public Task EmptyTrashAsync() => !_closed && _grid.IsTrashView ? AskAndDeleteAsync(null) : Task.CompletedTask;

    // ids: the selection; null: the whole Trash.
    private async Task AskAndDeleteAsync(long[]? ids)
    {
        if (_asking || Refused() || ids is []) return;   // []: all of the selection is on its way already
        TrashedFile[] files;
        _asking = true;
        try
        {
            var reading = Task.Run(() =>
            {
                Listing?.Invoke();
                return _host.Trash.List(ids);
            });
            _reading = reading;
            var listed = await reading;
            if (_closed) return;
            if (listed.Count == 0)
            {
                Toast(ids is null ? Strings.EmptyTrash : Strings.ToastDeleteNothing);
                return;
            }

            // All on their way: nothing to ask and nothing to say, as for Del and Restore.
            files = Free(listed);
            if (files.Length == 0) return;
            if (!await AskAsync(files, everything: ids is null) || _closed) return;
        }
        catch (RestorePendingException)
        {
            // The delete would be refused: nothing is asked.
            if (!_closed) Toast(Strings.ToastDeleteRestorePending);
            return;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Delete: the Trash could not be asked about: {e.Message}");
            if (!_closed) Toast(string.Format(CultureInfo.CurrentCulture, Strings.ToastDeleteNothingFailed, e.Message));
            return;
        }
        finally
        {
            _asking = false;
        }

        files = Free(files);   // some may be on their way since the question was shown
        if (files.Length == 0) return;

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
        // While a search streams, a file not yet shown counts as hidden: better said once too often than left out.
        if (everything && _grid.IsFiltered && AnyNotShown(files)) message += " " + Strings.EmptyTrashHidden;
        return _ui.Dialogs.ConfirmAsync(everything ? Strings.EmptyTrashTitle : Strings.DeleteForeverTitle, message,
            everything ? Strings.GridEmptyTrash : Strings.GridDeleteForever, cancelByDefault: true, danger: true);
    }

    // Ids, not counts: files on their way are not asked about, but their tiles are still there.
    private bool AnyNotShown(TrashedFile[] files)
    {
        var shown = Enumerable.Range(0, _grid.Items.Count).Select(_grid.Items.IdAt).ToHashSet();
        return files.Any(f => !shown.Contains(f.Id));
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
        var removal = new Removal { Asked = files.Length };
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
                removal.InUse += done.InUse.Count;
                removal.Freed += done.FreedBytes;
                // In neither list: restored meanwhile, or (no row) removed by the clean-up while the question was open.
                removal.Gone.AddRange(WithoutRow([.. batch.ExceptBy([.. done.Deleted, .. done.Missing], f => f.Id)]));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Delete failed: {e.Message}");
                removal.Error = e;
                var rowless = WithoutRow(batch);
                // These are refused before the commit: what has no row went by other means.
                if (e is LibraryBusyException or RestorePendingException or FilesRootUnavailableException) removal.Gone.AddRange(rowless);
                else
                {
                    // It may have failed after the commit: what has no row is deleted, but nobody knows whether its bytes went.
                    removal.Deleted.AddRange(rowless);
                    removal.Left += rowless.Count;
                }

                break;
            }
        }

        return removal;
    }

    private List<long> WithoutRow(TrashedFile[] batch)
    {
        if (batch.Length == 0) return [];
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
        // An Undo queued meanwhile may hold some of these ids and is no longer marked as running for them. That is
        // harmless: every move reads the row again.
        _busy.ExceptWith(taken);
        Say(null);
        if (_closed) return;
        HashSet<long> gone = [.. removal.Deleted, .. removal.Gone];
        if (gone.Count > 0)
        {
            _grid.Deleted(gone);
            _grid.RemoveAndRefocus(gone, _grid.RemoveRestored, someStayed: _grid.Selection.Count > 0);
            ForgetUndo(gone);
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
        if (removal.InUse > 0) sentences.Add(Plural(removal.InUse, Strings.ToastDeleteInUseOne, Strings.ToastDeleteInUseMany));
        if (removal.Missing > 0) sentences.Add(Plural(removal.Missing, Strings.ToastDeleteMissingOne, Strings.ToastDeleteMissingMany));
        // An error that left nothing behind is not told.
        if (removal.Error is { } error && deleted + removal.InUse + removal.Missing + removal.Gone.Count < removal.Asked)
        {
            sentences.Add(error switch
            {
                LibraryBusyException => Strings.ToastLibraryBusy,
                RestorePendingException => Strings.ToastDeleteRestorePending,
                // That one says that nothing was changed.
                FilesRootUnavailableException when deleted == 0 => Strings.ToastFilesUnavailable,
                _ => string.Format(CultureInfo.CurrentCulture,
                    deleted == 0 ? Strings.ToastDeleteNothingFailed : Strings.ToastDeleteFailed, error.Message),
            });
        }

        return sentences.Count > 0 ? string.Join(' ', sentences) : Strings.ToastDeleteNothing;
    }

    private sealed class Removal
    {
        public int Asked { get; init; }
        public List<long> Deleted { get; } = [];

        /// <summary>Had no row when their batch came: not deleted by this request.</summary>
        public List<long> Gone { get; } = [];
        public int Missing { get; set; }
        public int Left { get; set; }
        public int InUse { get; set; }
        public long Freed { get; set; }

        /// <summary>Why the request stopped before the end.</summary>
        public Exception? Error { get; set; }
    }
}
