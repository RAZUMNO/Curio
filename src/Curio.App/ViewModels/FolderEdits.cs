using System.Diagnostics;
using System.Globalization;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Folders;
using Curio.Core.Text;
using Curio.Core.Undo;
using Curio.Data.Folders;

namespace Curio.App.ViewModels;

/// <summary>
/// The user's changes of the folders: each asks what it needs, runs after the one before, is one step of the session's undo
/// history and says so with Undo. <see cref="CloseAsync"/> closes an open question and waits for the work in hand. Public
/// members are for the UI thread.
/// </summary>
public sealed partial class FolderEdits
{
    private const int BytesPerFolder = 200;
    private const int BytesPerMembership = 40;

    private readonly LibraryHost _host;
    private readonly UiContext _ui;
    private readonly UndoHistory _undo;
    private readonly CancellationTokenSource _closing = new();
    private Task _work = Task.CompletedTask;   // the library work in hand: what closing waits for, never a question
    private FolderNameViewModel? _nameDialog;
    private int _running;
    // What a Del already asked to delete: a held key asks again before the row is gone.
    private readonly HashSet<long> _deleting = [];
    private readonly HashSet<long> _deletingSmart = [];

    public FolderEdits(LibraryHost host, UiContext ui, UndoHistory undo)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(undo);
        (_host, _ui, _undo) = (host, ui, undo);
        UndoStep = step => UndoReport.RunAsync(undo, step, ui.Toasts);
    }

    /// <summary>What a toast's Undo does with its step (the page adds the grid's part).</summary>
    internal Func<IUndoStep, Task> UndoStep { get; set; }

    /// <summary>True while a change runs, its questions included: it has no step in the history yet.</summary>
    internal bool IsBusy => _running > 0;

    /// <summary>A change ended.</summary>
    internal event Action? Ended;

    /// <summary>A folder was made (by this class), with its id: the tree shows it.</summary>
    internal event Action<long>? Created;

    /// <summary>The change asked for last, its questions included.</summary>
    internal Task Running { get; private set; } = Task.CompletedTask;

    /// <summary>Asks for a name and makes a folder in <paramref name="parent"/> (null: at the top).</summary>
    public Task NewAsync(long? parent) => RunAsync(async ct =>
    {
        var name = parent is { } p ? _host.Folders.Tree.Get(p)?.Name : null;
        if (parent is not null && name is null)
        {
            Say(Strings.FoldersGone);
            return;
        }

        var dialog = new FolderNameViewModel(
            parent is null ? Strings.FoldersNewTitle : Strings.FoldersNewSubTitle,
            name is null ? Strings.FoldersNewPrompt : Format(Strings.FoldersNewSubPrompt, Shown(name)),
            Strings.FoldersCreate);
        await AskNameAsync(dialog, typed => _host.Folders.CreateAsync(parent, typed, ct), change =>
        {
            Created?.Invoke(change.Folder!.Value);
            return Format(Strings.FoldersDoneCreated, Shown(_host.Folders.Tree.Get(change.Folder!.Value)?.Name ?? ""));
        }, ct);
    });

    public Task RenameAsync(long folder) => RunAsync(async ct =>
    {
        if (_host.Folders.Tree.Get(folder) is not { } node)
        {
            Say(Strings.FoldersGone);
            return;
        }

        var dialog = new FolderNameViewModel(Strings.FoldersRenameTitle, Format(Strings.FoldersRenamePrompt, Shown(node.Name)),
            Strings.FoldersRename, node.Name);
        await AskNameAsync(dialog, typed => _host.Folders.RenameAsync(folder, typed, ct),
            change => Format(Strings.FoldersDoneRenamed, Shown(_host.Folders.Tree.Get(folder)?.Name ?? "")), ct);
    });

    /// <summary>Deletes the folder and those below it; asks first when there is anything in it.</summary>
    public Task DeleteAsync(long folder) => DeleteOnceAsync(_deleting, folder, async ct =>
    {
        var tree = _host.Folders.Tree;
        if (tree.Get(folder) is not { } node)
        {
            Say(Strings.FoldersGone);
            return;
        }

        var ids = tree.WithDescendants(folder);
        var content = await Work(FolderQueries.ContentAsync(_host.Session.Db, ids, ct));
        if (ct.IsCancellationRequested) return;
        var folders = ids.Count - 1;
        if (folders > 0 || content.Files > 0)
        {
            var sentences = new List<string> { Format(Strings.FoldersDeleteQuestion, Shown(node.Name)) };
            if (folders > 0) sentences.Add(folders == 1 ? Strings.FoldersDeleteOneSubfolder : Format(Strings.FoldersDeleteSubfolders, folders));
            if (content.Files > 0) sentences.Add(content.Files == 1 ? Strings.FoldersDeleteOneFile : Format(Strings.FoldersDeleteFiles, content.Files));
            sentences.Add(Strings.FoldersDeleteNoFile);
            var bytes = ((long)ids.Count * BytesPerFolder) + (content.Memberships * BytesPerMembership);
            sentences.Add(_undo.Fits(bytes) ? Strings.TagsCanUndo : Strings.TagsCannotUndo);
            if (!await _ui.Dialogs.ConfirmAsync(Strings.FoldersDeleteTitle, string.Join(' ', sentences), Strings.FoldersDeleteConfirm,
                    cancelByDefault: true, danger: true))
                return;
            if (ct.IsCancellationRequested) return;
        }

        var change = await Work(_host.Folders.DeleteAsync(folder, ct));
        if (ct.IsCancellationRequested) return;
        Report(change, _ => Format(Strings.FoldersDoneDeleted, Shown(node.Name)));
    });

    /// <summary>Puts the folder at <paramref name="index"/> among the folders in <paramref name="parent"/>.</summary>
    public Task MoveAsync(long folder, long? parent, int index) => RunAsync(async ct =>
    {
        var name = _host.Folders.Tree.Get(folder)?.Name ?? "";
        var change = await Work(_host.Folders.MoveAsync(folder, parent, index, ct));
        if (ct.IsCancellationRequested) return;
        Report(change, _ => Format(Strings.FoldersDoneMoved, Shown(name)));
    });

    /// <summary>
    /// Asks for a name and saves the search. A taken name is offered for "Update": <paramref name="replacing"/> is told the
    /// one that gets another search, <paramref name="saved"/> the id that now has this one.
    /// </summary>
    public Task SaveSmartAsync(SmartSearch search, bool subfoldersComeAlong, Action<SmartFolder> replacing, Action<long> saved) => RunAsync(async ct =>
    {
        var saves = search.Text.Length == 0 ? Strings.SmartFolderSavesEmpty : Format(Strings.SmartFolderSaves, Shown(search.Text));
        var dialog = new FolderNameViewModel(Strings.SmartFolderSaveTitle, Strings.SmartFolderSavePrompt, Strings.SmartFolderSave)
        {
            InputName = Strings.SmartFolderNameBox,
            Notice = subfoldersComeAlong ? saves + " " + Strings.SmartFolderSavesSubfolders : saves,
        };
        SmartFolder? Named(string typed) => FolderName.Clean(typed) is { } clean
            ? _host.Folders.Smart.FirstOrDefault(s => FolderName.Key(s.Name) == FolderName.Key(clean))
            : null;
        dialog.Apply = async (typed, _) =>
        {
            var existing = dialog.IsOffering ? Named(typed) : null;
            if (existing is not null) replacing(existing);
            var change = await Work(existing is null
                ? _host.Folders.SaveSmartAsync(typed, search, ct)
                : _host.Folders.UpdateSmartAsync(existing.Id, search, ct));
            if (ct.IsCancellationRequested) return "";
            if (change.Refusal == FolderRefusal.NameTaken && Named(typed) is { } taken)
            {
                dialog.Offer(Strings.SmartFolderUpdate);
                return Format(Strings.SmartFolderTakenOffer, Shown(taken.Name));
            }

            if (change.Refusal is { } refusal) return SmartRefusal(refusal);
            saved(change.Folder!.Value);
            Report(change, _ => Format(existing is null ? Strings.SmartFolderDoneSaved : Strings.SmartFolderDoneUpdated,
                Shown(SmartName(change.Folder.Value))), SmartRefusal);
            return null;
        };
        await ShowNameAsync(dialog);
    });

    public Task UpdateSmartAsync(long id, SmartSearch search) => RunAsync(async ct =>
    {
        var change = await Work(_host.Folders.UpdateSmartAsync(id, search, ct));
        if (ct.IsCancellationRequested) return;
        Report(change, _ => Format(Strings.SmartFolderDoneUpdated, Shown(SmartName(id))), SmartRefusal);
    });

    public Task RenameSmartAsync(long id) => RunAsync(async ct =>
    {
        if (_host.Folders.Smart.FirstOrDefault(s => s.Id == id) is not { } smart)
        {
            Say(Strings.SmartFolderGone);
            return;
        }

        var dialog = new FolderNameViewModel(Strings.SmartFolderRenameTitle, Format(Strings.SmartFolderRenamePrompt, Shown(smart.Name)),
            Strings.FoldersRename, smart.Name)
        {
            InputName = Strings.SmartFolderNameBox,
        };
        dialog.Apply = async (typed, _) =>
        {
            var change = await Work(_host.Folders.RenameSmartAsync(id, typed, ct));
            if (ct.IsCancellationRequested) return "";
            if (change.Refusal is { } refusal) return SmartRefusal(refusal);
            Report(change, _ => Format(Strings.SmartFolderDoneRenamed, Shown(SmartName(id))), SmartRefusal);
            return null;
        };
        await ShowNameAsync(dialog);
    });

    /// <summary>Without a question: it deletes only the saved search, and can be undone.</summary>
    public Task DeleteSmartAsync(long id) => DeleteOnceAsync(_deletingSmart, id, async ct =>
    {
        var name = SmartName(id);
        var change = await Work(_host.Folders.DeleteSmartAsync(id, ct));
        if (ct.IsCancellationRequested) return;
        Report(change, _ => Format(Strings.SmartFolderDoneDeleted, Shown(name)), SmartRefusal);
    });

    /// <summary>Puts the smart folder at <paramref name="index"/> among the others.</summary>
    public Task MoveSmartAsync(long id, int index) => RunAsync(async ct =>
    {
        var change = await Work(_host.Folders.MoveSmartAsync(id, index, ct));
        if (ct.IsCancellationRequested) return;
        Report(change, _ => Format(Strings.SmartFolderDoneMoved, Shown(SmartName(id))), SmartRefusal);
    });

    private string SmartName(long id) => _host.Folders.Smart.FirstOrDefault(s => s.Id == id)?.Name ?? "";

    private static string SmartRefusal(FolderRefusal refusal) => refusal switch
    {
        FolderRefusal.NameInvalid => Strings.SmartFolderNameInvalid,
        FolderRefusal.NameTaken => Strings.SmartFolderNameTaken,
        _ => Strings.SmartFolderGone,
    };

    /// <summary>The library is closing: closes an open dialog, cancels the change in hand and waits until it let go.</summary>
    internal async Task CloseAsync()
    {
        _closing.Cancel();
        var dialog = _nameDialog;
        dialog?.Dismiss();
        _picker?.Cancel();
        await _work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (dialog is not null) await dialog.Running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private async Task AskNameAsync(FolderNameViewModel dialog, Func<string, Task<FolderChange>> change,
        Func<FolderChange, string> done, CancellationToken ct)
    {
        dialog.Apply = async (typed, _) =>
        {
            var result = await Work(change(typed));
            if (ct.IsCancellationRequested) return "";
            if (result.Refusal is { } refusal) return Refusal(refusal);
            if (result.Undo is not null) Report(result, done);
            return null;
        };
        await ShowNameAsync(dialog);
    }

    private async Task ShowNameAsync(FolderNameViewModel dialog)
    {
        _nameDialog = dialog;
        try
        {
            await _ui.Dialogs.ShowFolderNameAsync(dialog);
        }
        finally
        {
            _nameDialog = null;
            await dialog.Running.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
            dialog.Dismiss();
        }
    }

    // A step, or why there is none.
    private void Report(FolderChange change, Func<FolderChange, string> done, Func<FolderRefusal, string>? refused = null)
    {
        if (change.Refusal is { } refusal)
        {
            Say((refused ?? Refusal)(refusal));
            return;
        }

        if (change.Undo is not { } step) return;
        var text = done(change);
        _undo.Push(step);
        _undo.Offer(step, text, _ui.Toasts, () => UndoStep(step));
    }

    private static string Refusal(FolderRefusal refusal) => refusal switch
    {
        FolderRefusal.NameInvalid => Strings.FoldersNameInvalid,
        FolderRefusal.NameTaken => Strings.FoldersNameTaken,
        FolderRefusal.IntoItself => Strings.FoldersIntoItself,
        _ => Strings.FoldersGone,
    };

    private Task DeleteOnceAsync(HashSet<long> deleting, long id, Func<CancellationToken, Task> delete)
    {
        if (!deleting.Add(id)) return Task.CompletedTask;
        return RunAsync(async ct =>
        {
            try
            {
                await delete(ct);
            }
            finally
            {
                deleting.Remove(id);
            }
        });
    }

    private Task RunAsync(Func<CancellationToken, Task> change)
    {
        if (_closing.IsCancellationRequested) return Task.CompletedTask;
        var previous = Running;
        _running++;
        return Running = RunAfterAsync(previous, change);
    }

    // Never throws.
    private async Task RunAfterAsync(Task previous, Func<CancellationToken, Task> change)
    {
        try
        {
            await previous;
            if (!_closing.IsCancellationRequested) await change(_closing.Token);
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Changing the folders failed: {e}");
            if (!_closing.IsCancellationRequested) Say(Format(Strings.FoldersFailed, e.Message));
        }
        finally
        {
            _running--;
            Ended?.Invoke();
        }
    }

    private Task<T> Work<T>(Task<T> task)
    {
        _work = Task.WhenAll(_work, task.ContinueWith(_ => { }, TaskScheduler.Default));
        return task;
    }

    private void Say(string text) => _ui.Toasts.Show(new ToastMessage(text, []));

    private static string Shown(string name) => DisplayText.SanitizeName(name);

    private static string Format(string format, object value) => string.Format(CultureInfo.CurrentCulture, format, value);
}
