using Curio.Core.Undo;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Folders;

/// <summary>
/// Putting a <see cref="FolderDelta"/> back, as far as it still can be. A folder that is gone counts as gone; a parent
/// that is gone is replaced by the top; what was changed again since is left as it is.
/// </summary>
public sealed partial class FolderService
{
    internal Task<UndoResult> UndoAsync(FolderDelta step, IProgress<int>? progress, CancellationToken ct) => Task.Run(async () =>
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        FoldersChanged? news = null;
        try
        {
            _closing.Token.ThrowIfCancellationRequested();   // a running undo finishes; one that had to wait does not start
            if (step.Moved.Count > 0) return await UndoOrderAsync(step, progress, n => news = n, ct).ConfigureAwait(false);
            if (!step.Structure && !step.OfSmart) return await UndoFilesAsync(step, progress, n => news = n, ct).ConfigureAwait(false);

            var (result, changed, after) = await _db.Writer.RunAsync((c, tx) =>
            {
                var written = step.PathBefore is null ? null : PathNow(c, tx, step);
                var (undone, what) = step.OfSmart ? PutSmart(c, tx, step)
                    : step.Created.Count > 0 ? TakeCreated(c, tx, step)
                    : step.Deleted.Count > 0 ? PutDeleted(c, tx, step)
                    : PutChanged(c, tx, step);
                // The texts follow the folder, and only when its name or place went back.
                if (what is not null && written is not null && FollowBack(c, tx, step, written)) what = what with { Smart = true };
                return (undone, what, what is null ? default : Read(c, tx, what.Tree, what.Smart));
            }, ct).ConfigureAwait(false);
            if (changed is not null)
            {
                if (changed.Tree) _index.FoldersChanged(Folders(step.Created, step.Deleted));
                Publish(after.Tree, after.Smart, after.Number);
                news = changed;
            }

            if (result.Restored > 0) progress?.Report(result.Restored);
            return result;
        }
        finally
        {
            _gate.Release();
            if (news is not null) Raise(news);
        }
    });

    // The path of the renamed or moved folder; null when it is gone.
    private static IReadOnlyList<string>? PathNow(SqliteConnection c, SqliteTransaction tx, FolderDelta step)
    {
        var folder = step.Changed!.Value.Old.Id;
        var tree = FolderRows.Load(c, tx);
        return tree.Get(folder) is null ? null : tree.PathOf(folder);
    }

    // Back at the path it had, the old texts come back. Elsewhere (the old parent is gone, or was renamed since) the old
    // texts would name no folder, so the texts are written anew for where it is now.
    private static bool FollowBack(SqliteConnection c, SqliteTransaction tx, FolderDelta step, IReadOnlyList<string> written)
    {
        var path = PathNow(c, tx, step)!;
        return path.SequenceEqual(step.PathBefore!, StringComparer.Ordinal)
            ? SmartRewrite.Restore(c, tx, step.Queries)
            : SmartRewrite.Folder(c, tx, written, path).Count > 0;
    }

    private static (UndoResult, FoldersChanged?) TakeCreated(SqliteConnection c, SqliteTransaction tx, FolderDelta step)
    {
        if (FolderRows.Row(c, tx, step.Created[0].Id) is not { } folder) return (new UndoResult(0, 1), null);
        using (var cmd = c.Cmd("""
            SELECT EXISTS (SELECT 1 FROM folder_files WHERE folder_id = $id) OR EXISTS (SELECT 1 FROM folders WHERE parent_id = $id)
            """, tx).P("$id", folder.Id))
        {
            if ((long)cmd.ExecuteScalar()! != 0) return (new UndoResult(0, 0, Kept: true), null);
        }

        Delete(c, tx, folder);
        return (new UndoResult(0, 0), new FoldersChanged(true, false, []));
    }

    private static (UndoResult, FoldersChanged?) PutDeleted(SqliteConnection c, SqliteTransaction tx, FolderDelta step)
    {
        var top = step.Deleted[0];
        if (FolderRows.Exists(c, tx, top.Id)) return (new UndoResult(0, 0), null);   // it is back already
        if (top.Parent is { } parent && !FolderRows.Exists(c, tx, parent)) top = top with { Parent = null };
        if (FolderRows.Child(c, tx, top.Parent, top.Key) is not null) return (new UndoResult(0, 0, NameTaken: true), null);

        var siblings = FolderRows.Siblings(c, tx, top.Parent);
        siblings.Insert(Math.Clamp(top.Position, 0, siblings.Count), top.Id);
        FolderRows.Insert(c, tx, top);
        // Back at the top because its parent is gone: a move, should the parent come back.
        if (top.Parent != step.Deleted[0].Parent)
            FolderRows.Left(c, tx, step.Deleted[0].Parent, top.Key, top.Id);
        foreach (var folder in step.Deleted.Skip(1)) FolderRows.Insert(c, tx, folder);
        FolderRows.Number(c, tx, siblings);
        var (put, gone) = PutRows(c, tx, step.Removed);
        return (new UndoResult(put.Distinct().Count(), gone.Count), new FoldersChanged(true, false, Holding(step.Removed)));
    }

    // A rename or a move: only what the step set, and only where the folder still has it.
    private static (UndoResult, FoldersChanged?) PutChanged(SqliteConnection c, SqliteTransaction tx, FolderDelta step)
    {
        var (old, set) = step.Changed!.Value;
        if (FolderRows.Row(c, tx, old.Id) is not { } now) return (new UndoResult(0, 1), null);
        var done = (new UndoResult(0, 0), new FoldersChanged(true, false, []));
        if (old.Name != set.Name)
        {
            if (now.Name != set.Name) return (new UndoResult(0, 0), null);
            if (FolderRows.Child(c, tx, now.Parent, old.Key) is { } other && other != old.Id)
                return (new UndoResult(0, 0, NameTaken: true), null);
            SetName(c, tx, old.Id, old.Name, old.Key);
            return done;
        }

        // Within one parent the place is what was moved; to another parent it was only where the folder went.
        if (now.Parent != set.Parent || (old.Parent == set.Parent && now.Position != set.Position)) return (new UndoResult(0, 0), null);
        var parent = old.Parent;
        if (parent is { } p)
        {
            var tree = FolderRows.Load(c, tx);
            if (tree.Get(p) is null) parent = null;
            // A newer move put the old parent below this folder; undoing that one unblocks this.
            else if (tree.IsInside(p, old.Id)) return (new UndoResult(0, 0, Blocked: true), null);
        }

        if (FolderRows.Child(c, tx, parent, now.Key) is { } namesake && namesake != old.Id)
            return (new UndoResult(0, 0, NameTaken: true), null);
        Place(c, tx, now, parent, old.Position);
        return done;
    }

    private async Task<UndoResult> UndoOrderAsync(
        FolderDelta step, IProgress<int>? progress, Action<FoldersChanged> tell, CancellationToken ct)
    {
        var (result, changed, exact) = await _db.Writer.RunAsync((c, tx) => MoveBack(c, tx, step), ct).ConfigureAwait(false);
        if (changed)
        {
            _orderStamps[step.Folder] = exact ? step.StampBefore : ++_lastStamp;
            _index.FoldersChanged([step.Folder]);
            tell(new FoldersChanged(false, false, [step.Folder]));
            progress?.Report(result.Restored);
        }

        return result;
    }

    // Where the folder is still as the step left it, the old places come back exactly. Otherwise each moved file goes
    // behind a file it came after.
    private static (UndoResult, bool Changed, bool Exact) MoveBack(SqliteConnection c, SqliteTransaction tx, FolderDelta step)
    {
        if (!FolderRows.Exists(c, tx, step.Folder)) return (new UndoResult(0, 1), false, false);
        var current = FolderRows.Order(c, tx, step.Folder);
        if (step.Left.AsSpan().SequenceEqual(FolderRows.Fingerprint(current)))
        {
            FolderRows.SetPositions(c, tx, step.Folder, step.Moved.Select(m => (m.File, m.Position)).Concat(step.Renumbered));
            return (new UndoResult(step.Moved.Count, 0), true, true);
        }

        var gone = Gone(c, tx, step.Moved.Select(m => m.File)).Count;
        var there = current.Select(e => e.File).ToHashSet();
        List<OrderRow> back = [.. step.Moved.Where(m => there.Contains(m.File))];
        var moved = back.Select(m => m.File).ToHashSet();
        var target = FolderRows.Behind([.. current.Where(e => !moved.Contains(e.File))], back);
        if (target.SequenceEqual(current.Select(e => e.File))) return (new UndoResult(0, gone), false, false);
        FolderRows.Arrange(c, tx, step.Folder, current, target, moved);
        return (new UndoResult(back.Count, gone), true, false);
    }

    // Puts removed files back into the folder they left. At their old places, unless the folder's order was changed
    // since or another file has one of those places now: then behind the files they came after.
    private static (List<long> Put, HashSet<long> Gone, bool Exact) PutBack(
        SqliteConnection c, SqliteTransaction tx, IReadOnlyList<MembershipRow> rows, bool sameOrder)
    {
        var folder = rows[0].Folder;
        var stayers = FolderRows.Order(c, tx, folder);
        var there = stayers.Select(e => e.File).ToHashSet();
        List<MembershipRow> back = [.. rows.Where(r => !there.Contains(r.File))];
        var taken = stayers.Select(e => e.Position).ToHashSet();
        var exact = sameOrder && !back.Exists(r => taken.Contains(r.Position));
        var (put, gone) = PutRows(c, tx, back);
        if (exact || put.Count == 0) return (put, gone, true);

        var moved = put.ToHashSet();
        var target = FolderRows.Behind(stayers, [.. back.Where(r => moved.Contains(r.File))
            .Select(r => new OrderRow(r.File, r.After ?? [], r.Position))]);
        FolderRows.Arrange(c, tx, folder, stayers, target, moved);
        return (put, gone, false);
    }

    private static HashSet<long> Gone(SqliteConnection c, SqliteTransaction tx, IEnumerable<long> files)
    {
        using var cmd = c.Cmd("SELECT value FROM json_each($files) WHERE value NOT IN (SELECT id FROM files)", tx)
            .P("$files", TagRows.Json(files));
        using var r = cmd.ExecuteReader();
        var gone = new HashSet<long>();
        while (r.Read()) gone.Add(r.GetInt64(0));
        return gone;
    }

    private async Task<UndoResult> UndoFilesAsync(
        FolderDelta step, IProgress<int>? progress, Action<FoldersChanged> tell, CancellationToken ct)
    {
        var restored = new HashSet<long>();
        var goneFiles = new HashSet<long>();
        var goneFolders = new HashSet<long>();
        var touched = new HashSet<long>();
        var adding = step.Removed.Count > 0;
        var rows = adding ? step.Removed : step.Added;
        try
        {
            // Removed files go back last part first: each part then lands in front of those already behind its neighbour.
            var parts = rows.Chunk(TagService.ChunkRows);
            foreach (var part in adding ? parts.Reverse() : parts)
            {
                ct.ThrowIfCancellationRequested();
                long[] folders = [.. part.Select(r => r.Folder).Distinct()];
                try
                {
                    var sameOrder = adding && Stamp(step.Folder) == step.StampAfter;
                    var (done, gone, missing, exact) = await _db.Writer.RunAsync((c, tx) =>
                    {
                        var missing = folders.Where(f => !FolderRows.Exists(c, tx, f)).ToList();
                        var (done, gone, exact) = adding ? PutBack(c, tx, part, sameOrder) : (TakeRows(c, tx, part), [], true);
                        return (done, gone, missing, exact);
                    }, ct).ConfigureAwait(false);
                    if (!exact) _orderStamps[step.Folder] = ++_lastStamp;
                    restored.UnionWith(done);
                    goneFiles.UnionWith(gone);
                    goneFolders.UnionWith(missing);
                    if (done.Count > 0) touched.UnionWith(folders.Except(missing));
                }
                finally
                {
                    _index.FoldersChanged(folders);
                }

                progress?.Report(restored.Count);
            }

            return new UndoResult(restored.Count, goneFiles.Count + goneFolders.Count);
        }
        finally
        {
            if (touched.Count > 0) tell(new FoldersChanged(false, false, [.. touched]));
        }
    }

    // Puts rows back with their place and time. Returns the files put back and those that no longer exist; a row whose
    // folder is gone, or whose file is in the folder again, is left out.
    private static (List<long> Put, HashSet<long> Gone) PutRows(SqliteConnection c, SqliteTransaction tx, IReadOnlyList<MembershipRow> rows)
    {
        var gone = Gone(c, tx, rows.Select(r => r.File));
        var put = new List<long>();
        using (var cmd = c.Cmd("""
            INSERT INTO folder_files(folder_id, file_id, position, added_at)
            SELECT id, $file, $position, $at FROM folders WHERE id = $folder
            ON CONFLICT DO NOTHING
            """, tx).P("$folder", 0L).P("$file", 0L).P("$position", 0L).P("$at", 0L))
        {
            foreach (var row in rows.Where(r => !gone.Contains(r.File)))
            {
                cmd.Parameters["$folder"].Value = row.Folder;
                cmd.Parameters["$file"].Value = row.File;
                cmd.Parameters["$position"].Value = row.Position;
                cmd.Parameters["$at"].Value = row.AddedAt;
                if (cmd.ExecuteNonQuery() == 1) put.Add(row.File);
            }
        }

        return (put, gone);
    }

    // Only the very rows of the step (same time): a file put into the folder again since is a later edit's and stays.
    private static List<long> TakeRows(SqliteConnection c, SqliteTransaction tx, IReadOnlyList<MembershipRow> rows)
    {
        var taken = new List<long>();
        using var cmd = c.Cmd("DELETE FROM folder_files WHERE folder_id = $folder AND file_id = $file AND added_at = $at", tx)
            .P("$folder", 0L).P("$file", 0L).P("$at", 0L);
        foreach (var row in rows)
        {
            cmd.Parameters["$folder"].Value = row.Folder;
            cmd.Parameters["$file"].Value = row.File;
            cmd.Parameters["$at"].Value = row.AddedAt;
            if (cmd.ExecuteNonQuery() == 1) taken.Add(row.File);
        }

        return taken;
    }
}
