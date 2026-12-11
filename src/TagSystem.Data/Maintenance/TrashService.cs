using System.Diagnostics;
using System.Security.Cryptography;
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

    // Hash rows found by the file they name: ix_known_hashes_file keeps these off a scan of known_hashes.
    internal const string ForgetSamePixelsSql =
        "UPDATE known_hashes SET status='deleted', do_not_reimport=$dn WHERE file_id=$id AND status='same_pixels' RETURNING algo, hash, phash";

    internal const string HandOverSql = """
        UPDATE known_hashes SET file_id=$to
         WHERE file_id=$from AND (status='same_pixels' OR (algo='pixel' AND hash=$px AND status='in_library'))
        """;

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
        PlaceFile(_s, fileId, layout);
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
        await _s.Db.Writer.RunAsync((c, tx) => RestoreRow(c, tx, FilesRepository.GetById(c, tx, fileId) ?? throw NotFound(fileId), now))
            .ConfigureAwait(false);
        _s.Crash.Hit(CrashPoint.RestoreAfterDb);
        PlaceFile(_s, fileId, layout);
    }

    /// <summary>
    /// The DB step of a restore, in the caller's writer transaction: a trashed <paramref name="row"/> gets its
    /// <c>restore_status</c> back (clearing it and <c>trashed_at</c>) and takes its pixel-hash row back unless a live file
    /// holds it. Returns false, changing nothing, when the row is not trashed. The caller then hits
    /// <see cref="CrashPoint.RestoreAfterDb"/> and puts the file in place (<see cref="PlaceFile(LibrarySession, long)"/>),
    /// holding the <see cref="MaintenanceGate"/> shared throughout, as <see cref="RestoreAsync"/> does.
    /// </summary>
    internal static bool RestoreRow(SqliteConnection c, SqliteTransaction tx, FileRow row, long now)
    {
        if (row.Status != "trashed") return false;
        FilesRepository.SetStatus(c, tx, row.Id, row.RestoreStatus ?? "inbox", null, null, now);
        if (row.PixelHash is { } px) TakePixelRowIfUnheld(c, tx, row.Id, px, now);
        return true;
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
            RemovePurgedFiles(batch.Files, layout);
            // A files-root move waiting for the gate goes first; the purge job runs again later for the rest.
            if (batch.Files.Count < PurgeBatchSize || _s.Maintenance.ExclusiveWaiting) return total;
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
        using var cmd = c.Cmd(ForgetSamePixelsSql, tx).P("$dn", dn).P("$id", fileId);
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
        using var cmd = c.Cmd(HandOverSql, tx).P("$to", to).P("$from", from).P("$px", px.ToArray());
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

    /// <summary>
    /// Puts the file where its row says now: in <c>.trash</c> when trashed, else in the store; an id without a row (purged)
    /// needs nothing. Start-up repair (Task 16) finishes an interrupted trash or restore with it, instead of moving the file
    /// itself. The caller holds <see cref="LibrarySession.Maintenance"/> shared, so the files root stays put. It takes
    /// <see cref="LibrarySession.TrashMoves"/> itself, re-reads the row under it on a reader connection and moves files:
    /// callers must not hold <c>TrashMoves</c> and must not be inside a writer turn.
    /// </summary>
    /// <exception cref="IOException">The target exists with other bytes (both copies are kept), or a move failed.</exception>
    internal static void PlaceFile(LibrarySession session, long fileId)
    {
        ArgumentNullException.ThrowIfNull(session);
        PlaceFile(session, fileId, session.Layout);
    }

    /// <summary>
    /// Start-up repair of a staged copy (spec §8, ST-M1-1): when a row names these bytes under <paramref name="ext"/>, puts
    /// <paramref name="stagedPath"/> where the row says (the store, or <c>.trash</c> when trashed), finishing a commit whose
    /// rename never happened. Same idempotent move and caller rules as <see cref="PlaceFile(LibrarySession, long)"/>: a target
    /// that already holds the row's size and SHA-256 means the move happened (NativeMove's link-then-unlink fallback can
    /// stop with both names), and the staged copy goes.
    /// </summary>
    /// <returns><see cref="StagedPlacement.NoRow"/> when no row names the bytes under this extension (nothing was touched).</returns>
    /// <exception cref="IOException">The target exists with other bytes (both copies are kept), or the move failed.</exception>
    internal static StagedPlacement PlaceStaged(LibrarySession session, string stagedPath, Hash256 sha, string ext)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (session.TrashMoves)
        {
            FileRow? row;
            using (var c = session.Db.OpenReader()) row = FilesRepository.GetBySha(c, null, sha);
            if (row is null || !string.Equals(row.Ext, ext, StringComparison.OrdinalIgnoreCase)) return StagedPlacement.NoRow;
            var layout = session.Layout;
            var target = row.Status == "trashed" ? layout.TrashPath(row.Sha256, row.Ext) : layout.StoredPath(row.Sha256, row.Ext);
            var moved = !session.Files.Exists(target);
            Move(session.Files, stagedPath, target, row);
            return moved ? StagedPlacement.Moved : StagedPlacement.AlreadyInPlace;
        }
    }

    private static void PlaceFile(LibrarySession s, long fileId, LibraryLayout layout)
    {
        lock (s.TrashMoves)
        {
            FileRow? row;
            using (var c = s.Db.OpenReader()) row = FilesRepository.GetById(c, null, fileId);
            if (row is not null) PlaceLocked(s.Files, row, layout);
        }
    }

    /// <summary><see cref="PlaceFile(LibrarySession, long)"/> for a row read under <see cref="LibrarySession.TrashMoves"/>, which the caller holds.</summary>
    private static void PlaceLocked(IFileStore files, FileRow row, LibraryLayout layout)
    {
        var stored = layout.StoredPath(row.Sha256, row.Ext);
        var trashed = layout.TrashPath(row.Sha256, row.Ext);
        if (row.Status == "trashed") Move(files, stored, trashed, row);
        else Move(files, trashed, stored, row);
    }

    /// <summary>
    /// Idempotent move. A target that exists has the same name, so it should hold the same bytes: the move already
    /// happened, and the source copy is deleted once the target is confirmed to hold the row's size and SHA-256. A target
    /// holding other bytes (bit rot, a partial copy) is not these bytes: both stay, since the source may be the only good
    /// copy, and the caller gets an <see cref="IOException"/>. A file found in neither place is left to the library check,
    /// which reports it missing.
    /// </summary>
    private static void Move(IFileStore files, string from, string to, FileRow row)
    {
        if (files.Stat(to) is { } target)
        {
            if (!files.Exists(from)) return;
            if (target.Size != row.Size || Sha256Of(files, to) != row.Sha256)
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

    private static Hash256 Sha256Of(IFileStore files, string path)
    {
        using var stream = files.OpenRead(path);
        return Hash256.FromBytes(SHA256.HashData(stream));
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
        PlaceLocked(_s.Files, row, layout);
        return true;
    }

    /// <summary>What <see cref="PlaceStaged"/> did: nothing (no row), moved the staged file into place, or deleted it because the row's file was already there.</summary>
    internal enum StagedPlacement { NoRow, Moved, AlreadyInPlace }

    private sealed record PurgedFile(long Id, Hash256 Sha256, string Ext);

    /// <summary>The batch's purged files, and the pHashes of <c>same_pixels</c> rows it marked deleted.</summary>
    private sealed record PurgedBatch(IReadOnlyList<PurgedFile> Files, IReadOnlyList<(ulong PHash, Hash256 Sha256)> Forgotten);
}
