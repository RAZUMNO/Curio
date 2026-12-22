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
        return EditFilesAsync(UndoKinds.FolderFilesRemoved, folder, files, (c, tx, chunk) =>
        {
            using var cmd = c.Cmd("""
                DELETE FROM folder_files WHERE folder_id = $folder AND file_id IN (SELECT value FROM json_each($files))
                RETURNING file_id, position, added_at
                """, tx).P("$folder", folder).P("$files", TagRows.Json(chunk));
            using var r = cmd.ExecuteReader();
            var removed = new List<MembershipRow>();
            while (r.Read()) removed.Add(new MembershipRow(folder, r.GetInt64(0), r.GetInt64(1), r.GetInt64(2)));
            return removed;
        }, step => step.Removed, progress, ct);
    }

    /// <summary>
    /// Runs <paramref name="chunk"/> over the files, a transaction each, on a worker thread. A failure after something was
    /// committed is returned with the step of that part (<see cref="EditResult.Error"/>); before that it is thrown.
    /// </summary>
    private Task<EditResult> EditFilesAsync(
        string kind, long folder, IReadOnlyList<long> files,
        Func<SqliteConnection, SqliteTransaction, long[], List<MembershipRow>> chunk,
        Func<FolderDelta, List<MembershipRow>> rows, IProgress<int>? progress, CancellationToken ct)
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

            var step = new FolderDelta(this, kind);
            var cancelled = false;
            Exception? error = null;
            try
            {
                var done = 0;
                foreach (var part in given.Distinct().Chunk(TagService.ChunkRows))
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
