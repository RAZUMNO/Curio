using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Library;
using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Repositories;
using Curio.Data.Sql;
using Curio.Data.Tags;

namespace Curio.Data.Maintenance;

/// <summary>
/// Trash, restore and purge (spec §8). The DB is the truth and the files follow (spec §9.2): each step commits, then puts
/// the file where the row now says, re-reading it under <see cref="LibrarySession.TrashMoves"/> (<see cref="TrashPlacement"/>
/// holds these rules, shared with Import review's Restore now and start-up repair). Every file step is
/// idempotent, so running an interrupted step again (or start-up repair) finishes it: a file already at its target is done,
/// and its source copy goes once the target is confirmed. All three hold the <see cref="MaintenanceGate"/> shared and throw
/// <see cref="LibraryBusyException"/> while a files-root move holds it or waits for it.
/// <para>
/// One pixel-hash row names a holder (<see cref="KnownHashesRepository.UpsertUnlessHeld"/>), and <c>same_pixels</c> rows
/// name that holder too. When the holder is trashed or purged, the rows go to the oldest live file with the same pixels, if
/// there is one; a restored file takes them back only when no live file holds them. Purge marks what is left
/// <c>deleted</c>, with <c>do_not_reimport</c> from "Remember deleted files". Trash and restore leave the near-match index
/// alone; purge demotes the file's entry to a hash-only one, so the deleted image still near-matches (spec §5 step 6).
/// </para>
/// </summary>
public sealed class TrashService
{
    private const long DayMs = 24L * 3600 * 1000;

    // Hash rows found by the file they name: ix_known_hashes_file keeps these off a scan of known_hashes.
    internal const string ForgetSamePixelsSql =
        "UPDATE known_hashes SET status='deleted', do_not_reimport=$dn, status_changed_at=$now WHERE file_id=$id AND status='same_pixels' RETURNING algo, hash, phash";

    private readonly LibrarySession _s;
    private readonly NearMatchIndex _near;

    public TrashService(LibrarySession session, NearMatchIndex nearMatch)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(nearMatch);
        _s = session;
        _near = nearMatch;
    }

    /// <summary>Files purged per transaction; a long backlog is purged in several.</summary>
    internal int PurgeBatchSize { get; init; } = 200;

    /// <summary>Test-only: runs after a batch's files were looked for and before the second proof of the files folder.</summary>
    internal Action? AfterFileChecksForTests { get; init; }

    private List<PurgedFile> Due(long cutoff, long after)
    {
        var due = new List<PurgedFile>();
        using var c = _s.Db.OpenReader();
        using var cmd = c.Cmd("SELECT id, sha256, ext FROM files WHERE status='trashed' AND trashed_at < $cut AND id > $after ORDER BY id LIMIT $n")
            .P("$cut", cutoff).P("$after", after).P("$n", PurgeBatchSize);
        using var r = cmd.ExecuteReader();
        while (r.Read()) due.Add(new PurgedFile(r.GetInt64(0), Hash256.FromBytes((byte[])r.GetValue(1)), r.GetString(2)));
        return due;
    }

    /// <summary>
    /// Sets <c>status = trashed</c> (keeping the old status in <c>restore_status</c>, <c>trashed_at</c> = now), then moves
    /// the file into <c>.trash</c>. A file already trashed keeps its trash time; only its file step runs again.
    /// </summary>
    /// <exception cref="KeyNotFoundException">No such file in the library.</exception>
    /// <exception cref="FilesRootUnavailableException">The files folder is not there; nothing changed.</exception>
    public async Task TrashAsync(long fileId)
    {
        _s.RequireFilesRoot();
        using var gate = _s.Maintenance.TryEnterShared() ?? throw new LibraryBusyException();
        var layout = _s.Layout;   // fixed while the gate is held: a files-root move needs it exclusively
        var now = _s.Clock.NowMs;
        TrashPlacement.RequireFileOrProof(_s, fileId, layout);
        using var stopped = await _s.StopReadersAsync(fileId).ConfigureAwait(false);
        await _s.Db.Writer.RunAsync((c, tx) =>
        {
            var row = FilesRepository.GetById(c, tx, fileId) ?? throw NotFound(fileId);
            if (row.Status == "trashed") return 0;
            FilesRepository.SetStatus(c, tx, fileId, "trashed", row.Status, now, now);
            if (row.PixelHash is { } px && TrashPlacement.PixelHolder(c, tx, px) == fileId && TrashPlacement.LiveTwin(c, tx, px, fileId) is long twin)
                TrashPlacement.HandOver(c, tx, fileId, twin, px);
            return 0;
        }).ConfigureAwait(false);
        _s.RaiseFileStatesChangedOf([fileId]);
        _s.Crash.Hit(CrashPoint.TrashAfterDb);
        TrashPlacement.PlaceFile(_s, fileId, layout);
    }

    /// <summary>
    /// Sets the status back to <c>restore_status</c> (clearing it and <c>trashed_at</c>), then moves the file back into
    /// the store. A file that is not trashed keeps its status; only its file step runs again.
    /// </summary>
    /// <exception cref="KeyNotFoundException">No such file in the library (it may have been purged).</exception>
    public async Task RestoreAsync(long fileId)
    {
        _s.RequireFilesRoot();
        using var gate = _s.Maintenance.TryEnterShared() ?? throw new LibraryBusyException();
        var layout = _s.Layout;
        var now = _s.Clock.NowMs;
        TrashPlacement.RequireFileOrProof(_s, fileId, layout);
        using var stopped = await _s.StopReadersAsync(fileId).ConfigureAwait(false);
        await _s.Db.Writer.RunAsync((c, tx) =>
        {
            TrashPlacement.RestoreRow(c, tx, FilesRepository.GetById(c, tx, fileId) ?? throw NotFound(fileId), now);
            return 0;
        }).ConfigureAwait(false);
        _s.RaiseFileStatesChangedOf([fileId]);
        _s.Crash.Hit(CrashPoint.RestoreAfterDb);
        TrashPlacement.PlaceFile(_s, fileId, layout);
    }

    /// <summary>
    /// Removes the files trashed longer than <c>TrashDays</c>, a bounded batch per transaction: the <c>files</c> row goes,
    /// its hashes become <c>deleted</c> (keeping <c>first_seen</c>), and then its file is removed from <c>.trash</c> (and
    /// from the store, where a failed trash move left it). Cancellation is checked between batches. When a files-root move
    /// waits for the <see cref="MaintenanceGate"/>, the purge stops after the current batch and lets it in: run it again
    /// later for the rest. Returns the number of files purged.
    /// </summary>
    public async Task<int> PurgeAsync(CancellationToken ct = default)
    {
        // Restored and not yet reconciled: a row may call a file trashed that the user has since brought back.
        if (_s.RestorePending) return 0;
        if (!_s.FilesRootAvailable) return 0;   // a purge forgets files: only when they can be removed with their rows
        using var gate = _s.Maintenance.TryEnterShared() ?? throw new LibraryBusyException();
        var layout = _s.Layout;
        var settings = _s.Settings;
        var cutoff = _s.Clock.NowMs - settings.TrashDays * DayMs;
        var dn = settings.RememberDeleted ? 1 : 0;
        var total = 0;
        var after = 0L;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var due = Due(cutoff, after);
            if (due.Count == 0 || !_s.ProveFilesRoot()) return total;
            after = due[^1].Id;
            var absent = due.Where(f => !_s.Files.Exists(layout.TrashPath(f.Sha256, f.Ext)) && !_s.Files.Exists(layout.StoredPath(f.Sha256, f.Ext)))
                .Select(f => f.Id).ToHashSet();
            AfterFileChecksForTests?.Invoke();
            // Again: files that were not found count as gone only when the folder is still the library's.
            if (!_s.ProveFilesRoot()) return total;
            // An absent file's row is forgotten only in a folder that shows a file of ours, and not one the user vouched for.
            var forget = absent.Count > 0 && !_s.FilesRootVouched && FilesRootProbe.ShowsOurFiles(_s.Files, _s.Db, layout);
            var ids = due.Select(f => f.Id).Where(id => forget || !absent.Contains(id)).ToList();
            var batch = await _s.Db.Writer.RunAsync((c, tx) => PurgeBatch(c, tx, ids, cutoff, dn, _s.Clock.NowMs), ct).ConfigureAwait(false);
            total += batch.Files.Count;
            if (batch.Files.Count > 0) _s.RaiseFileStatesChanged(batch.Tags);
            _near.IfLoaded(i =>
            {
                foreach (var p in batch.Files) i.Demote(p.Id, p.Sha256);              // a no-op for a file without a pHash
                foreach (var (ph, sha) in batch.Forgotten) i.Add(ph, new PHashRef(null, sha));
            });
            _s.Crash.Hit(CrashPoint.PurgeAfterCommit);
            using (await _s.StopReadersAsync([.. batch.Files.Select(p => p.Id)]).ConfigureAwait(false))
                RemovePurgedFiles(batch.Files, layout);
            await DeleteThumbnailsAsync(batch.Files).ConfigureAwait(false);
            // A files-root move waiting for the gate goes first; the purge job runs again later for the rest.
            if (due.Count < PurgeBatchSize || _s.Maintenance.ExclusiveWaiting) return total;
        }
    }

    /// <summary>
    /// The purged files' rows in <c>thumbs.db</c> go too. Best effort: ids are never reused, so a row left behind (a failed
    /// write, a crash) names no file and is never shown; a thumbnail rebuild drops it.
    /// </summary>
    private async Task DeleteThumbnailsAsync(IReadOnlyList<PurgedFile> purged)
    {
        try
        {
            await _s.Thumbs.DeleteFilesAsync([.. purged.Select(p => p.Id)]).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Purge: could not delete the thumbnails of {purged.Count} purged file(s): {e.Message}");
        }
    }

    private static KeyNotFoundException NotFound(long fileId) => new($"File {fileId} is not in the library.");

    // Writer thread.
    private static PurgedBatch PurgeBatch(SqliteConnection c, SqliteTransaction tx, IReadOnlyList<long> ids, long cutoff, int dn, long now)
    {
        var rows = new List<(PurgedFile File, byte[] Md5, Hash256? Pixel)>();
        foreach (var id in ids)
        {
            // Read again: restored meanwhile stays.
            using var cmd = c.Cmd("SELECT id, sha256, ext, md5, pixel_hash FROM files WHERE id=$id AND status='trashed' AND trashed_at < $cut", tx)
                .P("$id", id).P("$cut", cutoff);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) continue;
            var px = r.GetBlobOrNull(4);
            rows.Add((new PurgedFile(r.GetInt64(0), Hash256.FromBytes(r.GetBlobOrNull(1)!), r.GetString(2)), r.GetBlobOrNull(3)!,
                px is null ? null : Hash256.FromBytes(px)));
        }

        var forgotten = new List<(ulong, Hash256)>();
        var tags = TagRows.Of(c, tx, rows.Select(x => x.File.Id));   // before the rows go with the files
        foreach (var (f, md5, pixel) in rows)
        {
            if (pixel is { } px)
            {
                if (TrashPlacement.LiveTwin(c, tx, px, f.Id) is long twin) TrashPlacement.HandOver(c, tx, f.Id, twin, px);
                else ForgetSamePixels(c, tx, f.Id, dn, now, forgotten);
                Forget(c, tx, HashAlgo.Pixel, px.ToArray(), f.Id, dn, now);   // a no-op once handed over
            }

            Forget(c, tx, HashAlgo.Sha256, f.Sha256.ToArray(), f.Id, dn, now);
            Forget(c, tx, HashAlgo.Md5, md5, f.Id, dn, now);
            // A held near match of this file now matches its deleted hash, as one arriving after the purge would.
            using (var cmd = c.Cmd("UPDATE import_review SET match_hash=$sha WHERE match_file_id=$id", tx).P("$sha", f.Sha256.ToArray()).P("$id", f.Id))
                cmd.ExecuteNonQuery();
            using (var cmd = c.Cmd("DELETE FROM files WHERE id=$id", tx).P("$id", f.Id))
                cmd.ExecuteNonQuery();   // file names go with it; references to it become NULL
        }

        return new PurgedBatch([.. rows.Select(x => x.File)], forgotten, tags);
    }

    /// <summary>The <c>in_library</c> row of a hash held by this file becomes <c>deleted</c> (at <paramref name="now"/>); <c>first_seen</c> stays.</summary>
    private static void Forget(SqliteConnection c, SqliteTransaction tx, HashAlgo algo, byte[] hash, long fileId, int dn, long now)
    {
        using var cmd = c.Cmd("UPDATE known_hashes SET status='deleted', do_not_reimport=$dn, status_changed_at=$now WHERE algo=$a AND hash=$h AND file_id=$id AND status='in_library'", tx)
            .P("$now", now).P("$dn", dn).P("$a", KnownHashesRepository.ToDb(algo)).P("$h", hash).P("$id", fileId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Other bytes with this file's pixels become <c>deleted</c> too, so "you deleted this" holds for every version of it.
    /// Their pHashes join <paramref name="forgotten"/>: a reload has them as hash-only entries now.
    /// </summary>
    private static void ForgetSamePixels(SqliteConnection c, SqliteTransaction tx, long fileId, int dn, long now, List<(ulong, Hash256)> forgotten)
    {
        using var cmd = c.Cmd(ForgetSamePixelsSql, tx).P("$dn", dn).P("$now", now).P("$id", fileId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.GetString(0) == "sha256" && r.GetInt64OrNull(2) is long ph) forgotten.Add((unchecked((ulong)ph), Hash256.FromBytes(r.GetBlobOrNull(1)!)));
        }
    }

    /// <summary>
    /// Removes the files of purged rows: the <c>.trash</c> copy, and a store copy left by a trash whose move never happened
    /// (a crash, a failed move), which the library check would otherwise adopt as a new file. Imports rename into the store
    /// without <see cref="LibrarySession.TrashMoves"/>, so a store copy is not deleted where it lies: it is moved into
    /// <c>.trash</c> first and deleted there only while still no row names these bytes. Bytes with a row again (imported anew,
    /// perhaps trashed again) are put where that row says instead, so a duplicate in <c>.trash</c> goes once the store copy is
    /// confirmed. Best effort: the library check deals with a leftover whose purge committed.
    /// </summary>
    private void RemovePurgedFiles(IReadOnlyList<PurgedFile> purged, LibraryLayout layout)
    {
        var files = _s.Files;
        lock (_s.TrashMoves)
        {
            using var c = _s.Db.OpenReader();
            foreach (var p in purged)
            {
                var trashed = layout.TrashPath(p.Sha256, p.Ext);
                var stored = layout.StoredPath(p.Sha256, p.Ext);
                try
                {
                    if (PlaceForNewRow(c, p.Sha256, layout)) continue;
                    if (files.Exists(trashed)) files.Delete(trashed);
                    if (!files.Exists(stored)) continue;
                    files.MoveAtomic(stored, trashed);
                    if (PlaceForNewRow(c, p.Sha256, layout)) continue;   // imported anew meanwhile: its file goes back
                    files.Delete(trashed);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning($"Purge: could not remove the files of '{trashed}', the library check deals with them later: {e.Message}");
                }
            }
        }
    }

    /// <summary>Under <see cref="LibrarySession.TrashMoves"/>: when a row names these bytes again, puts its file where it says and returns true.</summary>
    private bool PlaceForNewRow(SqliteConnection c, Hash256 sha, LibraryLayout layout)
    {
        if (FilesRepository.GetBySha(c, null, sha) is not { } row) return false;
        TrashPlacement.PlaceLocked(_s.Files, row, layout);
        return true;
    }

    private sealed record PurgedFile(long Id, Hash256 Sha256, string Ext);

    /// <summary>The batch's purged files, and the pHashes of <c>same_pixels</c> rows it marked deleted.</summary>
    private sealed record PurgedBatch(IReadOnlyList<PurgedFile> Files, IReadOnlyList<(ulong PHash, Hash256 Sha256)> Forgotten, IReadOnlyList<long> Tags);
}
