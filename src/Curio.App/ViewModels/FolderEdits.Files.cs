using System.Diagnostics;
using System.Globalization;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Search;
using Curio.Core.Undo;
using Curio.Data.Folders;
using Curio.Data.Tags;

namespace Curio.App.ViewModels;

/// <summary>
/// The changes of which files are in a folder. Each takes the ids it is given, which are those selected at the key press or
/// the click, so that what is selected later is not touched.
/// </summary>
public sealed partial class FolderEdits
{
    private const int RecentFolders = 20;

    private readonly List<long> _recent = [];   // the folders files were added to, the last one first
    private FolderPickerViewModel? _picker;
    private bool _picking;   // a picker is open, or waits for the change before it

    /// <summary>Files are no longer shown by the open folder: the folder and their ids.</summary>
    internal event Action<long, IReadOnlyCollection<long>>? FilesLeft;

    /// <summary>"Add to folder…": asks which folder, makes it when that was chosen, and adds the files.</summary>
    public Task PickAndAddAsync(IReadOnlyList<long> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        long[] ids = [.. files];
        if (ids.Length == 0 || _picking) return Task.CompletedTask;   // F held down
        _picking = true;
        return RunAsync(async ct =>
        {
            var picker = _picker = new FolderPickerViewModel(() => _host.Folders.Tree, _recent, ids.Length);
            try
            {
                await _ui.Dialogs.ShowFolderPickerAsync(picker);
            }
            finally
            {
                _picker = null;
                _picking = false;
            }

            if (ct.IsCancellationRequested || picker.Chosen is not { } chosen) return;
            var made = new List<IUndoStep>();
            var folder = chosen.Folder ?? await MakeAsync(chosen.Create!, made, ct);
            if (folder is { } target && !ct.IsCancellationRequested) await AddAsync(target, ids, made, ct);
            else Keep(made);
        });
    }

    /// <summary>Files dropped on a folder.</summary>
    public Task AddFilesAsync(long folder, IReadOnlyList<long> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        long[] ids = [.. files];
        return ids.Length == 0 ? Task.CompletedTask : RunAsync(ct => AddAsync(folder, ids, [], ct));
    }

    /// <summary>Takes the files out of the folder that is shown; those of its subfolders stay, and are counted.</summary>
    public Task RemoveFilesAsync(FolderScope shown, IReadOnlyList<long> files)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(files);
        long[] ids = [.. files];
        if (ids.Length == 0) return Task.CompletedTask;
        return RunAsync(async ct =>
        {
            if (_host.Folders.Tree.Get(shown.Folder) is not { } node)
            {
                Say(Strings.FoldersGone);
                return;
            }

            if (!await AskTooLargeAsync(ids.Length, ct)) return;
            var result = await Work(_host.Folders.RemoveFilesAsync(shown.Folder, ids, null, ct));
            if (ct.IsCancellationRequested) return;
            IReadOnlySet<long> stay = new HashSet<long>();
            if (shown.WithSubfolders)
            {
                long[] below = [.. _host.Folders.Tree.WithDescendants(shown.Folder).Where(f => f != shown.Folder)];
                if (below.Length > 0) stay = await Work(FolderQueries.InAsync(_host.Session.Db, below, ids, ct));
                if (ct.IsCancellationRequested) return;
            }

            // After a failure or a stop only the database knows which left: the grid reads again by itself.
            if (result.Error is null && !result.Cancelled) FilesLeft?.Invoke(shown.Folder, [.. ids.Where(f => !stay.Contains(f))]);
            var text = new List<string>();
            if (result.Changed == 1) text.Add(Format(Strings.FoldersRemovedOne, Shown(node.Name)));
            else if (result.Changed > 1) text.Add(Format(Strings.FoldersRemovedMany, result.Changed, Shown(node.Name)));
            if (stay.Count == 1) text.Add(Strings.FoldersStayOne);
            else if (stay.Count > 1) text.Add(Format(Strings.FoldersStayMany, stay.Count));
            Tell(result, string.Join(' ', text));
        });
    }

    /// <summary>Puts the files right before <paramref name="before"/> in the folder's own order (null: at the end).</summary>
    public Task MoveFilesAsync(long folder, IReadOnlyList<long> files, long? before)
    {
        ArgumentNullException.ThrowIfNull(files);
        long[] ids = [.. files];
        if (ids.Length == 0) return Task.CompletedTask;
        return RunAsync(async ct =>
        {
            var result = await Work(_host.Folders.MoveFilesAsync(folder, ids, before, ct));
            if (ct.IsCancellationRequested || _host.Folders.Tree.Get(folder) is not { } node) return;
            Tell(result, result.Changed == 0 ? ""
                : result.Changed == 1 ? Format(Strings.FoldersMovedOne, Shown(node.Name))
                : Format(Strings.FoldersMovedMany, result.Changed, Shown(node.Name)));
        });
    }

    // The folders of the path that are missing, from the top; their steps go into made. Null when one was refused.
    private async Task<long?> MakeAsync(IReadOnlyList<string> path, List<IUndoStep> made, CancellationToken ct)
    {
        long? parent = null;
        for (var i = 1; i <= path.Count; i++)
        {
            if (_host.Folders.Tree.Find([.. path.Take(i)]) is { } there)
            {
                parent = there.Id;
                continue;
            }

            var change = await Work(_host.Folders.CreateAsync(parent, path[i - 1], ct));
            if (ct.IsCancellationRequested) return null;
            if (change.Refusal is { } refusal)
            {
                Say(Refusal(refusal));
                return null;
            }

            made.Add(change.Undo!);
            parent = change.Folder;
        }

        return parent;
    }

    private async Task AddAsync(long folder, long[] ids, List<IUndoStep> made, CancellationToken ct)
    {
        if (_host.Folders.Tree.Get(folder) is null)
        {
            Keep(made);
            Say(Strings.FoldersGone);
            return;
        }

        if (!await AskTooLargeAsync(ids.Length, ct))
        {
            Keep(made);
            return;
        }

        EditResult result;
        try
        {
            result = await Work(_host.Folders.AddFilesAsync(folder, ids, null, ct));
        }
        catch
        {
            Keep(made);   // the new folders can still be undone
            throw;
        }

        if (result.Undo is { } added) made.Add(added);
        if (ct.IsCancellationRequested) return;
        _recent.Remove(folder);
        _recent.Insert(0, folder);
        if (_recent.Count > RecentFolders) _recent.RemoveAt(RecentFolders);
        var name = FolderPickerViewModel.Path(_host.Folders.Tree.PathOf(folder));
        var text = result.Changed == 0 ? Format(Strings.FoldersAlreadyThere, name)
            : result.Changed == 1 ? Format(Strings.FoldersAddedOne, name)
            : Format(Strings.FoldersAddedMany, result.Changed, name);
        Tell(result, text, made.Count > 1 ? new FolderSteps(made) : made.FirstOrDefault());
    }

    private Task<bool> AskTooLargeAsync(int files, CancellationToken ct)
    {
        return _undo.Fits((long)files * BytesPerMembership) ? Task.FromResult(true) : AskAsync();

        async Task<bool> AskAsync() =>
            await _ui.Dialogs.ConfirmAsync(Strings.TagsUndoTooLargeTitle, Strings.TagsUndoTooLargeMessage,
                Strings.TagsUndoTooLargeContinue, cancelByDefault: true, danger: true)
            && !ct.IsCancellationRequested;
    }

    private void Tell(EditResult result, string text) => Tell(result, text, result.Undo);

    // Pushes the step and says what was done, with Undo. A failure part of the way says so instead.
    private void Tell(EditResult result, string text, IUndoStep? step)
    {
        if (result.Error is { } error)
        {
            Trace.TraceWarning($"Changing a folder's files failed: {error}");
            text = Format(Strings.FoldersFailed, error.Message);
        }

        if (step is not null) _undo.Push(step);
        if (text.Length == 0) return;
        // Nothing changed: there is nothing to offer an Undo for.
        if (step is null) Say(text);
        else _undo.Offer(step, text, _ui.Toasts, () => UndoStep(step));
    }

    private void Keep(List<IUndoStep> made)
    {
        if (made.Count > 0) _undo.Push(made.Count == 1 ? made[0] : new FolderSteps(made));
    }

    private static string Format(string format, object first, object second) =>
        string.Format(CultureInfo.CurrentCulture, format, first, second);

    /// <summary>
    /// New folders and the files added to them as one step: undone from the last to the first, so that the folders are empty
    /// when their turn comes. A part that was undone is not run again.
    /// </summary>
    private sealed class FolderSteps(IReadOnlyList<IUndoStep> steps) : IUndoStep
    {
        private readonly List<IUndoStep> _left = [.. steps];
        private UndoResult _done = new(0, 0);

        public string Kind => UndoKinds.FolderFilesAdded;

        public int Files { get; } = steps.Sum(s => s.Files);

        public long Bytes { get; } = steps.Sum(s => s.Bytes);

        public async Task<UndoResult> UndoAsync(IProgress<int>? progress, CancellationToken ct)
        {
            while (_left.Count > 0)
            {
                var result = await _left[^1].UndoAsync(progress, ct).ConfigureAwait(false);
                _left.RemoveAt(_left.Count - 1);
                _done = new UndoResult(_done.Restored + result.Restored, _done.Gone + result.Gone,
                    Kept: _done.Kept || result.Kept);
            }

            return _done;
        }
    }
}
