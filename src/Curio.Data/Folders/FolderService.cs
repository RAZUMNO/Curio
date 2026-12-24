using System.Diagnostics;
using Curio.Core.Folders;
using Curio.Core.Time;
using Curio.Core.Undo;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Folders;

/// <param name="Tree">Folders were made, renamed, moved or deleted.</param>
/// <param name="Smart">Smart folders changed.</param>
/// <param name="Files">The folders whose files changed.</param>
public sealed record FoldersChanged(bool Tree, bool Smart, IReadOnlyCollection<long> Files)
{
    /// <summary>Told through <see cref="FolderService.Committed"/>: not a change made here, mostly an import's, which tells many.</summary>
    public bool Elsewhere { get; init; }
}

public enum FolderRefusal { NameInvalid, NameTaken, IntoItself, Gone }

/// <param name="Refusal">Why nothing was changed; null when it was done or there was nothing to do.</param>
/// <param name="Folder">The folder made or changed; null when refused.</param>
/// <param name="Undo">Null when nothing changed.</param>
public sealed record FolderChange(FolderRefusal? Refusal, long? Folder, IUndoStep? Undo);

/// <summary>
/// The writer of folders and the files in them (the import commits add theirs through <see cref="FolderRows"/> and tell
/// <see cref="Committed"/>). Edits and undos run one at a time; each tells the <see cref="TagIndex"/> after every commit,
/// then shows the new <see cref="Tree"/> and raises <see cref="Changed"/>. Safe to call from any thread.
/// </summary>
public sealed partial class FolderService : IAsyncDisposable
{
    private readonly SqliteDatabase _db;
    private readonly TagIndex _index;
    private readonly IClock _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _closing = new();   // never disposed: a late call still links to it

    // Positions of different times compare only within one stamp of a folder's order: a move gives it a new one, and an
    // undo that puts the old places back gives the old one. In memory, as the undo steps are; used only under _gate.
    private readonly Dictionary<long, long> _orderStamps = [];
    private long _lastStamp;

    // Snapshots are numbered inside the writer, so in the order of the commits they saw.
    private readonly Lock _publish = new();
    private long _snapshots;
    private long _published;
    private volatile FolderTree _tree = FolderTree.Empty;

    // What Committed was told and the running reload has not read yet.
    private readonly Lock _news = new();
    private readonly HashSet<long> _newsFiles = [];
    private bool _newsTree;
    private bool _newsSmart;
    private bool _newsWaiting;
    private bool _reloading;

    private FolderService(SqliteDatabase db, TagIndex index, IClock clock) => (_db, _index, _clock) = (db, index, clock);

    /// <summary>Reads the folders, and gives the index its <see cref="TagIndex.Folders"/>.</summary>
    public static Task<FolderService> OpenAsync(SqliteDatabase db, TagIndex index, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(clock);
        return Task.Run(() =>
        {
            var service = new FolderService(db, index, clock);
            using var c = db.OpenReader();
            using var tx = c.BeginTransaction(deferred: true);
            index.Folders = service._tree = FolderRows.Load(c, tx);
            service._smart = LoadSmart(c, tx);
            return service;
        });
    }

    /// <summary>A change or an undo holds the service now.</summary>
    public bool IsBusy => _gate.CurrentCount == 0;

    /// <summary>The folders as of the last change.</summary>
    public FolderTree Tree => _tree;

    /// <summary>Raised on a worker thread after the index was told.</summary>
    public event Action<FoldersChanged>? Changed;

    /// <summary>Tests only: runs inside the transaction of a folder change after it rewrote saved texts.</summary>
    internal Action? AfterRewrite { get; set; }

    /// <summary>Tests only: runs after <see cref="Committed"/>'s reload has read, before what it read is shown.</summary>
    internal Action? ReloadRead { get; set; }

    /// <summary>Tests only: the reload that runs or ran last.</summary>
    internal Task Reloading { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Closing the library: edits running or waiting are cancelled (what they committed stays), a running undo is finished,
    /// and the task ends when the service neither writes nor reads any more. Later calls are cancelled.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        Task reload;
        lock (_news)
        {
            _closing.Cancel();   // not CancelAsync: the linked tokens must be cancelled before this goes on
            reload = Reloading;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        _gate.Release();
        await reload.ConfigureAwait(false);
    }

    private long Stamp(long folder) => _orderStamps.GetValueOrDefault(folder);

    private CancellationTokenSource UntilClosed(CancellationToken ct) => CancellationTokenSource.CreateLinkedTokenSource(ct, _closing.Token);

    /// <summary>Makes a folder, the last in <paramref name="parent"/> (null: at the top).</summary>
    public Task<FolderChange> CreateAsync(long? parent, string name, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(name);
        return ChangeAsync(UndoKinds.FolderCreated, (c, tx, tree, step) =>
        {
            if (FolderName.Clean(name) is not { } shown) return Refused(FolderRefusal.NameInvalid);
            if (parent is { } p && tree.Get(p) is null) return Refused(FolderRefusal.Gone);
            var key = FolderName.Key(shown);
            if (tree.Children(parent).Any(f => f.Key == key)) return Refused(FolderRefusal.NameTaken);
            var target = new FolderTarget(parent, [shown], tree.Moves);   // by hand: there is nothing to follow
            var folder = FolderRows.Ensure(c, tx, target, _clock.NowMs, out _);
            step.Created.Add(FolderRows.Row(c, tx, folder)!.Value);
            return (null, folder);
        }, ct);
    }

    public Task<FolderChange> RenameAsync(long folder, string name, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(name);
        return ChangeAsync(UndoKinds.FolderRenamed, (c, tx, tree, step) =>
        {
            if (FolderName.Clean(name) is not { } shown) return Refused(FolderRefusal.NameInvalid);
            if (FolderRows.Row(c, tx, folder) is not { } old || tree.Get(folder) is null) return Refused(FolderRefusal.Gone);
            if (old.Name == shown) return (null, folder);
            var renamed = old with { Name = shown, Key = FolderName.Key(shown) };
            if (tree.Children(old.Parent).Any(f => f.Id != folder && f.Key == renamed.Key)) return Refused(FolderRefusal.NameTaken);
            SetName(c, tx, folder, renamed.Name, renamed.Key);
            step.Changed = (old, renamed);
            Rewrite(c, tx, tree, step);
            return (null, folder);
        }, ct);
    }

    /// <param name="index">The place among the folders in <paramref name="parent"/>, the moved one not counted.</param>
    public Task<FolderChange> MoveAsync(long folder, long? parent, int index, CancellationToken ct) =>
        ChangeAsync(UndoKinds.FolderMoved, (c, tx, tree, step) =>
        {
            if (FolderRows.Row(c, tx, folder) is not { } old || tree.Get(folder) is null) return Refused(FolderRefusal.Gone);
            if (parent is { } p)
            {
                if (tree.Get(p) is null) return Refused(FolderRefusal.Gone);
                if (tree.IsInside(p, folder)) return Refused(FolderRefusal.IntoItself);
            }

            if (tree.Children(parent).Any(f => f.Id != folder && f.Key == old.Key)) return Refused(FolderRefusal.NameTaken);
            var place = Math.Clamp(index, 0, tree.Children(parent).Count(f => f.Id != folder));
            if (parent == old.Parent && place == old.Position) return (null, folder);
            Place(c, tx, old, parent, place);
            step.Changed = (old, old with { Parent = parent, Position = place });
            if (parent != old.Parent) Rewrite(c, tx, tree, step);
            return (null, folder);
        }, ct);

    // The saved texts follow the folder that was renamed or moved to another parent.
    private void Rewrite(SqliteConnection c, SqliteTransaction tx, FolderTree before, FolderDelta step)
    {
        var folder = step.Changed!.Value.Old.Id;
        step.PathBefore = before.PathOf(folder);
        step.Queries.AddRange(SmartRewrite.Folder(c, tx, step.PathBefore, FolderRows.Load(c, tx).PathOf(folder)));
        AfterRewrite?.Invoke();
    }

    /// <summary>Deletes the folder and all below it. The files stay in the library.</summary>
    public Task<FolderChange> DeleteAsync(long folder, CancellationToken ct) =>
        ChangeAsync(UndoKinds.FolderDeleted, (c, tx, tree, step) =>
        {
            var ids = tree.WithDescendants(folder);
            if (ids.Count == 0) return Refused(FolderRefusal.Gone);
            foreach (var id in ids) step.Deleted.Add(FolderRows.Row(c, tx, id)!.Value);
            using (var cmd = c.Cmd("""
                SELECT folder_id, file_id, position, added_at FROM folder_files
                 WHERE folder_id IN (SELECT value FROM json_each($folders))
                """, tx).P("$folders", TagRows.Json(ids)))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read()) step.Removed.Add(new MembershipRow(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3)));
            }

            Delete(c, tx, step.Deleted[0]);
            return (null, folder);
        }, ct);

    /// <summary>
    /// Another writer committed a change of the folders, the smart folders or the files in these folders: tells the index,
    /// reads again and raises <see cref="Changed"/>. Returns at once; calls made while one is read are read together.
    /// </summary>
    public void Committed(bool tree, bool smart, IReadOnlyCollection<long> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        long[] folders = [.. files];
        _index.FoldersChanged(folders);
        lock (_news)
        {
            if (_closing.IsCancellationRequested) return;
            _newsTree |= tree;
            _newsSmart |= smart;
            _newsFiles.UnionWith(folders);
            _newsWaiting = true;
            if (_reloading) return;
            _reloading = true;
            Reloading = Task.Run(ReloadAsync);
        }
    }

    private async Task ReloadAsync()
    {
        while (true)
        {
            FoldersChanged change;
            lock (_news)
            {
                if (!_newsWaiting || _closing.IsCancellationRequested)
                {
                    _reloading = false;
                    return;
                }

                change = new FoldersChanged(_newsTree, _newsSmart, [.. _newsFiles]) { Elsewhere = true };
                (_newsTree, _newsSmart, _newsWaiting) = (false, false, false);
                _newsFiles.Clear();
            }

            try
            {
                if (change.Tree || change.Smart)
                {
                    // Read on the writer: no commit can lie between the snapshot and its number.
                    var (tree, smart, number) = await _db.Writer.RunAsync((c, tx) => (
                        change.Tree ? FolderRows.Load(c, tx) : null, change.Smart ? LoadSmart(c, tx) : null, ++_snapshots), _closing.Token)
                        .ConfigureAwait(false);
                    ReloadRead?.Invoke();
                    Publish(tree, smart, number);
                    if (change.Tree) _index.FoldersChanged([]);   // what was made from the older tree meanwhile
                }

                Raise(change);
            }
            catch (OperationCanceledException) when (_closing.IsCancellationRequested)
            {
                // closing: nothing is shown any more
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceError($"Reading the folders again failed: {e}");
                lock (_news)
                {
                    // Read with the next news; not at once, which could fail without end.
                    _newsTree |= change.Tree;
                    _newsSmart |= change.Smart;
                }

                if (change.Files.Count > 0) Raise(new FoldersChanged(false, false, change.Files) { Elsewhere = true });
            }
        }
    }

    // Each of the two is replaced only by a newer read; null: not read.
    private void Publish(FolderTree? tree, IReadOnlyList<SmartFolder>? smart, long number)
    {
        lock (_publish)
        {
            if (tree is not null && number > _published)
            {
                _published = number;
                _index.Folders = tree;
                _tree = tree;
            }

            if (smart is not null && number > _publishedSmart)
            {
                _publishedSmart = number;
                _smart = smart;
            }
        }
    }

    private void Raise(FoldersChanged change) => Listeners.Raise(Changed, change, "folder");

    private static (FolderRefusal?, long?) Refused(FolderRefusal refusal) => (refusal, null);

    /// <summary>
    /// One change of the folders in one transaction. <paramref name="work"/> gets the tree as it is in that transaction,
    /// fills the step and writes nothing when it refuses.
    /// </summary>
    private Task<FolderChange> ChangeAsync(
        string kind, Func<SqliteConnection, SqliteTransaction, FolderTree, FolderDelta, (FolderRefusal?, long?)> work,
        CancellationToken ct) => Task.Run(async () =>
    {
        using var linked = UntilClosed(ct);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        var step = new FolderDelta(this, kind);
        (FolderRefusal? Refusal, long? Folder) result;
        FoldersChanged? news = null;
        try
        {
            Snapshot after;
            (result, after) = await _db.Writer.RunAsync((c, tx) =>
            {
                var done = work(c, tx, FolderRows.Load(c, tx), step);
                return (done, step.IsEmpty ? default : Read(c, tx, step.Structure, step.OfSmart || step.Queries.Count > 0));
            }, linked.Token).ConfigureAwait(false);
            if (!step.IsEmpty)
            {
                news = new FoldersChanged(step.Structure, after.Smart is not null, Holding(step.Removed));
                if (step.Structure) _index.FoldersChanged(Folders(step.Created, step.Deleted));
                Publish(after.Tree, after.Smart, after.Number);
            }
        }
        finally
        {
            _gate.Release();
        }

        if (news is not null) Raise(news);
        step.Seal();
        return new FolderChange(result.Refusal, result.Folder, step.IsEmpty ? null : step);
    });

    private readonly record struct Snapshot(FolderTree? Tree, IReadOnlyList<SmartFolder>? Smart, long Number);

    // What a change left, numbered; only inside the writer.
    private Snapshot Read(SqliteConnection c, SqliteTransaction tx, bool tree, bool smart) =>
        new(tree ? FolderRows.Load(c, tx) : null, smart ? LoadSmart(c, tx) : null, ++_snapshots);

    private static long[] Folders(IEnumerable<FolderRow> one, IEnumerable<FolderRow> other) => [.. one.Concat(other).Select(f => f.Id)];

    private static long[] Holding(IEnumerable<MembershipRow> rows) => [.. rows.Select(r => r.Folder).Distinct()];

    private static void SetName(SqliteConnection c, SqliteTransaction tx, long folder, string name, string key)
    {
        using (var row = c.Cmd("SELECT parent_id FROM folders WHERE id = $id", tx).P("$id", folder))
            FolderRows.Leave(c, tx, folder, row.ExecuteScalar() as long?, key);
        using var cmd = c.Cmd("UPDATE folders SET name = $name, name_key = $key WHERE id = $id", tx)
            .P("$name", name).P("$key", key).P("$id", folder);
        cmd.ExecuteNonQuery();
    }

    // Takes the folder out of its siblings and puts it into the new ones at that place; both are numbered again.
    private static void Place(SqliteConnection c, SqliteTransaction tx, FolderRow folder, long? parent, int index)
    {
        FolderRows.Leave(c, tx, folder.Id, parent, folder.Key);
        using (var cmd = c.Cmd("UPDATE folders SET parent_id = $parent WHERE id = $id", tx).P("$parent", parent).P("$id", folder.Id))
            cmd.ExecuteNonQuery();
        if (parent != folder.Parent) FolderRows.Number(c, tx, FolderRows.Siblings(c, tx, folder.Parent));
        var siblings = FolderRows.Siblings(c, tx, parent);
        siblings.Remove(folder.Id);
        siblings.Insert(Math.Clamp(index, 0, siblings.Count), folder.Id);
        FolderRows.Number(c, tx, siblings);
    }

    // The cascade takes the folders below and every membership.
    private static void Delete(SqliteConnection c, SqliteTransaction tx, FolderRow folder)
    {
        using (var cmd = c.Cmd("DELETE FROM folders WHERE id = $id", tx).P("$id", folder.Id))
            cmd.ExecuteNonQuery();
        FolderRows.Number(c, tx, FolderRows.Siblings(c, tx, folder.Parent));
    }
}
