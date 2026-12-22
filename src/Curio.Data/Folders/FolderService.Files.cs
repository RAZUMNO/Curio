using Curio.Core.Undo;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Folders;

/// <summary>
/// Files in folders. Edits and their undo write at most <see cref="TagService.ChunkRows"/> rows per transaction, so that
/// imports are not held up; progress counts the files done; a cancelled edit keeps the finished transactions and returns a
/// step for exactly those.
/// </summary>
public sealed partial class FolderService
{
    /// <summary>
    /// Puts the files at the end of the folder, in the given order. Those in it already and those that no longer exist are
    /// skipped; nothing happens when the folder is gone.
    /// </summary>
    public Task<EditResult> AddFilesAsync(long folder, IReadOnlyList<long> files, IProgress<int>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(files);
        return EditFilesAsync(UndoKinds.FolderFilesAdded, folder, files, (c, tx, chunk) =>
        {
            var now = _clock.NowMs;
            using var cmd = c.Cmd("""
                INSERT INTO folder_files(folder_id, file_id, position, added_at)
                SELECT d.id, j.value,
                       (SELECT ifnull(max(position), 0) FROM folder_files WHERE folder_id = d.id) + 1024 * row_number() OVER (ORDER BY j.key),
                       $now
                  FROM folders d, json_each($files) j
                 WHERE d.id = $folder AND d.kind = 'manual'
                   AND j.value IN (SELECT id FROM files)
                   AND NOT EXISTS (SELECT 1 FROM folder_files m WHERE m.folder_id = d.id AND m.file_id = j.value)
                RETURNING file_id, position
                """, tx).P("$folder", folder).P("$files", TagRows.Json(chunk)).P("$now", now);
            using var r = cmd.ExecuteReader();
            var added = new List<MembershipRow>();
            while (r.Read()) added.Add(new MembershipRow(folder, r.GetInt64(0), r.GetInt64(1), now));
            return added;
        }, step => step.Added, progress, ct);
    }

    /// <summary>Takes the files out of this folder; they stay in the library and in other folders.</summary>
    public Task<EditResult> RemoveFilesAsync(long folder, IReadOnlyList<long> files, IProgress<int>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(files);
        var runs = new Dictionary<long, long[]>();   // each file leaving → what it came after
        return EditFilesAsync(UndoKinds.FolderFilesRemoved, folder, files, (c, tx, chunk) =>
        {
            using var cmd = c.Cmd("""
                DELETE FROM folder_files WHERE folder_id = $folder AND file_id IN (SELECT value FROM json_each($files))
                RETURNING file_id, position, added_at
                """, tx).P("$folder", folder).P("$files", TagRows.Json(chunk));
            using var r = cmd.ExecuteReader();
            var removed = new List<MembershipRow>();
            while (r.Read())
            {
                var file = r.GetInt64(0);
                removed.Add(new MembershipRow(folder, file, r.GetInt64(1), r.GetInt64(2), runs.GetValueOrDefault(file)));
            }

            return [.. removed.OrderBy(m => m.Position).ThenBy(m => m.File)];
        }, step => step.Removed, progress, ct, (c, tx, step, given) =>
        {
            // In the folder's order, so that a cancelled removal leaves no file of the selection between those it took
            // and their neighbours.
            var rows = FolderRows.Leaving(FolderRows.Order(c, tx, folder), [.. given]);
            foreach (var row in rows) runs.Add(row.File, row.After);
            step.StampBefore = step.StampAfter = Stamp(folder);
            return [.. rows.Select(row => row.File), .. given.Where(f => !runs.ContainsKey(f))];
        });
    }

    /// <summary>
    /// Puts the files, in the order they have in the folder, right before <paramref name="before"/> (null, or a file that is
    /// not in the folder: at the end). Files not in the folder are ignored; when <paramref name="before"/> is moved itself,
    /// the next one that is not stands for it. One transaction, however many files.
    /// </summary>
    public Task<EditResult> MoveFilesAsync(long folder, IReadOnlyList<long> files, long? before, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(files);
        var given = files.ToHashSet();   // the selection as it is now
        return Task.Run(async () =>
        {
            using var linked = UntilClosed(ct);
            var step = new FolderDelta(this, UndoKinds.FolderOrder) { Folder = folder };
            try
            {
                await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
                try
                {
                    await _db.Writer.RunAsync((c, tx) => { Move(c, tx, step, given, before); return 0; }, linked.Token)
                        .ConfigureAwait(false);
                    if (!step.IsEmpty)
                    {
                        step.StampBefore = Stamp(folder);
                        step.StampAfter = _orderStamps[folder] = ++_lastStamp;
                        _index.FoldersChanged([folder]);
                    }
                }
                finally
                {
                    _gate.Release();
                }
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                return new EditResult(0, true, null);
            }

            if (step.IsEmpty) return new EditResult(0, false, null);
            Raise(new FoldersChanged(false, false, [folder]));
            step.Seal();
            return new EditResult(step.Files, false, step);
        });
    }

    /// <summary>Fills the step; leaves it empty when the order stays as it is.</summary>
    private static void Move(SqliteConnection c, SqliteTransaction tx, FolderDelta step, HashSet<long> given, long? before)
    {
        var current = FolderRows.Order(c, tx, step.Folder);
        var rows = FolderRows.Leaving(current, given);
        var moved = rows.Select(r => r.File).ToHashSet();
        var target = current.Select(e => e.File).Where(f => !moved.Contains(f)).ToList();

        var at = before is { } wanted ? current.FindIndex(e => e.File == wanted) : -1;
        long? stands = at < 0 ? null : current.Skip(at).Where(e => !moved.Contains(e.File)).Select(e => (long?)e.File).FirstOrDefault();
        target.InsertRange(stands is { } next ? target.IndexOf(next) : target.Count, rows.Select(r => r.File));
        if (target.SequenceEqual(current.Select(e => e.File))) return;
        if (FolderRows.Arrange(c, tx, step.Folder, current, target, moved))
            step.Renumbered.AddRange(current.Where(e => !moved.Contains(e.File)));
        step.Moved.AddRange(rows);
        step.Left = FolderRows.Fingerprint(FolderRows.Order(c, tx, step.Folder));
    }

    /// <summary>
    /// Runs <paramref name="chunk"/> over the files, a transaction each, on a worker thread. A failure after something was
    /// committed is returned with the step of that part (<see cref="EditResult.Error"/>); before that it is thrown.
    /// </summary>
    private Task<EditResult> EditFilesAsync(
        string kind, long folder, IReadOnlyList<long> files,
        Func<SqliteConnection, SqliteTransaction, long[], List<MembershipRow>> chunk,
        Func<FolderDelta, List<MembershipRow>> rows, IProgress<int>? progress, CancellationToken ct,
        Func<SqliteConnection, SqliteTransaction, FolderDelta, long[], long[]>? prepare = null)
    {
        long[] given = [.. files];   // the selection as it is now
        return Task.Run(async () =>
        {
            using var linked = UntilClosed(ct);
            ct = linked.Token;
            try
            {
                await _gate.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new EditResult(0, true, null);
            }

            var step = new FolderDelta(this, kind) { Folder = folder };
            var cancelled = false;
            Exception? error = null;
            try
            {
                var done = 0;
                long[] wanted = [.. given.Distinct()];
                if (prepare is not null)
                {
                    try
                    {
                        wanted = await _db.Writer.RunAsync((c, tx) => prepare(c, tx, step, wanted), ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        // cancelled while queued: the loop below sees it
                    }
                }

                foreach (var part in wanted.Chunk(TagService.ChunkRows))
                {
                    if (ct.IsCancellationRequested)
                    {
                        cancelled = true;
                        break;
                    }

                    try
                    {
                        rows(step).AddRange(await _db.Writer.RunAsync((c, tx) => chunk(c, tx, part), ct).ConfigureAwait(false));
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        cancelled = true;   // cancelled while queued: this transaction never ran
                        break;
                    }
                    finally
                    {
                        _index.FoldersChanged([folder]);
                    }

                    done += part.Length;
                    progress?.Report(done);
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException && !step.IsEmpty)
            {
                error = e;
            }
            finally
            {
                _gate.Release();
                if (!step.IsEmpty) Raise(new FoldersChanged(false, false, [folder]));
            }

            step.Seal();
            return new EditResult(step.Files, cancelled, step.IsEmpty ? null : step, error);
        });
    }
}
