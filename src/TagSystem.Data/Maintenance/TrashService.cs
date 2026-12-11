using System.Diagnostics;
using Microsoft.Data.Sqlite;
using TagSystem.Core.Files;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Core.Library;
using TagSystem.Data.Import;
using TagSystem.Data.Library;
using TagSystem.Data.Repositories;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Maintenance;

/// <summary>
/// Trash, restore and purge (spec §8). The DB is the truth and the files follow (spec §9.2): each step commits, then puts
/// the file where the row now says, re-reading it under <see cref="LibrarySession.TrashMoves"/>. Every file step is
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
    private const string Live = "status IN ('inbox', 'archived') AND storage = 'store'";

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

    /// <summary>
    /// Sets <c>status = trashed</c> (keeping the old status in <c>restore_status</c>, <c>trashed_at</c> = now), then moves
    /// the file into <c>.trash</c>. A file already trashed keeps its trash time; only its file step runs again.
    /// </summary>
    /// <exception cref="KeyNotFoundException">No such file in the library.</exception>
    public async Task TrashAsync(long fileId)
    {
        using var gate = _s.Maintenance.TryEnterShared() ?? throw new LibraryBusyException();
        var layout = _s.Layout;   // fixed while the gate is held: a files-root move needs it exclusively
        var now = _s.Clock.NowMs;
        await _s.Db.Writer.RunAsync((c, tx) =>
        {
            var row = FilesRepository.GetById(c, tx, fileId) ?? throw NotFound(fileId);
            if (row.Status == "trashed") return 0;
            FilesRepository.SetStatus(c, tx, fileId, "trashed", row.Status, now, now);
            if (row.PixelHash is { } px && PixelHolder(c, tx, px) == fileId && LiveTwin(c, tx, px, fileId) is long twin) HandOver(c, tx, fileId, twin, px);
            return 0;
        }).ConfigureAwait(false);
        _s.Crash.Hit(CrashPoint.TrashAfterDb);
        PlaceFile(fileId, layout);
    }

    /// <summary>
    /// Sets the status back to <c>restore_status</c> (clearing it and <c>trashed_at</c>), then moves the file back into
    /// the store. A file that is not trashed keeps its status; only its file step runs again.
    /// </summary>
    /// <exception cref="KeyNotFoundException">No such file in the library (it may have been purged).</exception>
    public async Task RestoreAsync(long fileId)
    {
        using var gate = _s.Maintenance.TryEnterShared() ?? throw new LibraryBusyException();
        var layout = _s.Layout;
        var now = _s.Clock.NowMs;
        await _s.Db.Writer.RunAsync((c, tx) =>
        {
            var row = FilesRepository.GetById(c, tx, fileId) ?? throw NotFound(fileId);
            if (row.Status != "trashed") return 0;
            FilesRepository.SetStatus(c, tx, fileId, row.RestoreStatus ?? "inbox", null, null, now);
            if (row.PixelHash is { } px) TakePixelRowIfUnheld(c, tx, fileId, px, now);
            return 0;
        }).ConfigureAwait(false);
        _s.Crash.Hit(CrashPoint.RestoreAfterDb);
        PlaceFile(fileId, layout);
    }

    /// <summary>
    /// Removes the files trashed longer than <c>TrashDays</c>, a bounded batch per transaction: the <c>files</c> row goes,
    /// its hashes become <c>deleted</c> (keeping <c>first_seen</c>), and then its file is deleted from <c>.trash</c>.
    /// Cancellation is checked between batches. Returns the number of files purged.
    /// </summary>
    public async Task<int> PurgeAsync(CancellationToken ct = default)
    {
        using var gate = _s.Maintenance.TryEnterShared() ?? throw new LibraryBusyException();
        var layout = _s.Layout;
        var settings = _s.Settings;
        var cutoff = _s.Clock.NowMs - settings.TrashDays * DayMs;
        var dn = settings.RememberDeleted ? 1 : 0;
        var total = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var batch = await _s.Db.Writer.RunAsync((c, tx) => PurgeBatch(c, tx, cutoff, dn), ct).ConfigureAwait(false);
            if (batch.Files.Count == 0) return total;
            total += batch.Files.Count;
            _near.IfLoaded(i =>
            {
                foreach (var p in batch.Files) i.Demote(p.Id, p.Sha256);              // a no-op for a file without a pHash
                foreach (var (ph, sha) in batch.Forgotten) i.Add(ph, new PHashRef(null, sha));
            });
            _s.Crash.Hit(CrashPoint.PurgeAfterCommit);
            DeleteFromTrash(batch.Files, layout);
            if (batch.Files.Count < PurgeBatchSize) return total;
        }
    }

    private static KeyNotFoundException NotFound(long fileId) => new($"File {fileId} is not in the library.");

    // Writer thread.
    private PurgedBatch PurgeBatch(SqliteConnection c, SqliteTransaction tx, long cutoff, int dn)
    {
        var rows = new List<(PurgedFile File, byte[] Md5, Hash256? Pixel)>();
        using (var cmd = c.Cmd("SELECT id, sha256, ext, md5, pixel_hash FROM files WHERE status='trashed' AND trashed_at < $cut ORDER BY id LIMIT $n", tx)
                   .P("$cut", cutoff).P("$n", PurgeBatchSize))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                var px = r.GetBlobOrNull(4);
                rows.Add((new PurgedFile(r.GetInt64(0), Hash256.FromBytes(r.GetBlobOrNull(1)!), r.GetString(2)), r.GetBlobOrNull(3)!,
                    px is null ? null : Hash256.FromBytes(px)));
            }
        }

        var forgotten = new List<(ulong, Hash256)>();
        foreach (var (f, md5, pixel) in rows)
        {
            if (pixel is { } px)
            {
                if (LiveTwin(c, tx, px, f.Id) is long twin) HandOver(c, tx, f.Id, twin, px);
                else ForgetSamePixels(c, tx, f.Id, dn, forgotten);
                Forget(c, tx, HashAlgo.Pixel, px.ToArray(), f.Id, dn);   // a no-op once handed over
            }

            Forget(c, tx, HashAlgo.Sha256, f.Sha256.ToArray(), f.Id, dn);
            Forget(c, tx, HashAlgo.Md5, md5, f.Id, dn);
            // A held near match of this file now matches its deleted hash, as one arriving after the purge would.
            using (var cmd = c.Cmd("UPDATE import_review SET match_hash=$sha WHERE match_file_id=$id", tx).P("$sha", f.Sha256.ToArray()).P("$id", f.Id))
                cmd.ExecuteNonQuery();
            using (var cmd = c.Cmd("DELETE FROM files WHERE id=$id", tx).P("$id", f.Id))
                cmd.ExecuteNonQuery();   // file names go with it; references to it become NULL
        }

        return new PurgedBatch([.. rows.Select(x => x.File)], forgotten);
    }

    /// <summary>The <c>in_library</c> row of a hash held by this file becomes <c>deleted</c>; <c>first_seen</c> stays.</summary>
    private static void Forget(SqliteConnection c, SqliteTransaction tx, HashAlgo algo, byte[] hash, long fileId, int dn)
    {
        using var cmd = c.Cmd("UPDATE known_hashes SET status='deleted', do_not_reimport=$dn WHERE algo=$a AND hash=$h AND file_id=$id AND status='in_library'", tx)
            .P("$dn", dn).P("$a", KnownHashesRepository.ToDb(algo)).P("$h", hash).P("$id", fileId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Other bytes with this file's pixels become <c>deleted</c> too, so "you deleted this" holds for every version of it.
    /// Their pHashes join <paramref name="forgotten"/>: a reload has them as hash-only entries now.
    /// </summary>
    private static void ForgetSamePixels(SqliteConnection c, SqliteTransaction tx, long fileId, int dn, List<(ulong, Hash256)> forgotten)
    {
        using var cmd = c.Cmd("UPDATE known_hashes SET status='deleted', do_not_reimport=$dn WHERE file_id=$id AND status='same_pixels' RETURNING algo, hash, phash", tx)
            .P("$dn", dn).P("$id", fileId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.GetString(0) == "sha256" && r.GetInt64OrNull(2) is long ph) forgotten.Add((unchecked((ulong)ph), Hash256.FromBytes(r.GetBlobOrNull(1)!)));
        }
    }

    private static long? PixelHolder(SqliteConnection c, SqliteTransaction tx, Hash256 px) =>
        KnownHashesRepository.Get(c, tx, HashAlgo.Pixel, px.ToArray()) is { Status: KnownHashStatus.InLibrary, FileId: long holder } ? holder : null;

    /// <summary>The oldest live file other than <paramref name="fileId"/> with these pixels (<c>ix_files_pixel</c>), or null.</summary>
    private static long? LiveTwin(SqliteConnection c, SqliteTransaction tx, Hash256 px, long fileId)
    {
        using var cmd = c.Cmd($"SELECT id FROM files WHERE pixel_hash=$px AND id<>$id AND {Live} ORDER BY id LIMIT 1", tx)
            .P("$px", px.ToArray()).P("$id", fileId);
        return cmd.ExecuteScalar() is long id ? id : null;
    }

    private static bool IsLive(SqliteConnection c, SqliteTransaction tx, long fileId)
    {
        using var cmd = c.Cmd($"SELECT count(*) FROM files WHERE id=$id AND {Live}", tx).P("$id", fileId);
        return (long)cmd.ExecuteScalar()! > 0;
    }

    /// <summary>The pixel-hash row of <paramref name="px"/>, when <paramref name="from"/> holds it, and every <c>same_pixels</c> row naming <paramref name="from"/> go to <paramref name="to"/>.</summary>
    private static void HandOver(SqliteConnection c, SqliteTransaction tx, long from, long to, Hash256 px)
    {
        using var cmd = c.Cmd("""
            UPDATE known_hashes SET file_id=$to
             WHERE file_id=$from AND (status='same_pixels' OR (algo='pixel' AND hash=$px AND status='in_library'))
            """, tx).P("$to", to).P("$from", from).P("$px", px.ToArray());
        cmd.ExecuteNonQuery();
    }

    /// <summary>A restored file holds its pixel hash again unless a live file does: from a trashed holder it takes the <c>same_pixels</c> rows too.</summary>
    private static void TakePixelRowIfUnheld(SqliteConnection c, SqliteTransaction tx, long fileId, Hash256 px, long now)
    {
        var holder = PixelHolder(c, tx, px);
        if (holder == fileId || (holder is long other && IsLive(c, tx, other))) return;
        if (holder is long trashed) HandOver(c, tx, trashed, fileId, px);
        else KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Pixel, px.ToArray(), KnownHashStatus.InLibrary, fileId, null, null, false), now);
    }

    /// <summary>Puts the file where its row says now: in <c>.trash</c> when trashed, else in the store. A purged row needs nothing.</summary>
    private void PlaceFile(long fileId, LibraryLayout layout)
    {
        lock (_s.TrashMoves)
        {
            FileRow? row;
            using (var c = _s.Db.OpenReader()) row = FilesRepository.GetById(c, null, fileId);
            if (row is null) return;
            var stored = layout.StoredPath(row.Sha256, row.Ext);
            var trashed = layout.TrashPath(row.Sha256, row.Ext);
            if (row.Status == "trashed") Move(stored, trashed, row);
            else Move(trashed, stored, row);
        }
    }

    /// <summary>
    /// Idempotent move. A target that exists has the same name, so the same SHA-256: the move already happened, and the
    /// source copy is deleted once the target is confirmed with the row's size. A target of another size is not these
    /// bytes: both stay, and the caller gets an <see cref="IOException"/>. A file found in neither place is left to the
    /// library check, which reports it missing.
    /// </summary>
    private void Move(string from, string to, FileRow row)
    {
        var files = _s.Files;
        if (files.Stat(to) is { } target)
        {
            if (!files.Exists(from)) return;
            if (target.Size != row.Size)
                throw new IOException($"Cannot move file {row.Id}: '{to}' exists with other content; both copies are kept for the library check.");
            files.Delete(from);
            return;
        }

        if (!files.Exists(from))
        {
            Trace.TraceWarning($"Trash: file {row.Id} is in neither '{from}' nor '{to}'; the library check reports it as missing.");
            return;
        }

        files.MoveAtomic(from, to);
    }

    /// <summary>
    /// Deletes purged files from <c>.trash</c>, except where a row for the same bytes exists again (imported anew, perhaps
    /// trashed or being restored): that row may need the file. Best effort: the library check deletes a leftover whose
    /// purge committed.
    /// </summary>
    private void DeleteFromTrash(IReadOnlyList<PurgedFile> purged, LibraryLayout layout)
    {
        lock (_s.TrashMoves)
        {
            using var c = _s.Db.OpenReader();
            foreach (var p in purged)
            {
                if (FilesRepository.GetBySha(c, null, p.Sha256) is not null) continue;
                var path = layout.TrashPath(p.Sha256, p.Ext);
                try
                {
                    if (_s.Files.Exists(path)) _s.Files.Delete(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning($"Purge: could not delete '{path}', the library check removes it later: {e.Message}");
                }
            }
        }
    }

    private sealed record PurgedFile(long Id, Hash256 Sha256, string Ext);

    /// <summary>The batch's purged files, and the pHashes of <c>same_pixels</c> rows it marked deleted.</summary>
    private sealed record PurgedBatch(IReadOnlyList<PurgedFile> Files, IReadOnlyList<(ulong PHash, Hash256 Sha256)> Forgotten);
}
