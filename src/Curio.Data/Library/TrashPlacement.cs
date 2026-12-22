using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Library;
using Curio.Data.Repositories;
using Curio.Data.Sql;

namespace Curio.Data.Library;

/// <summary>
/// The restore and placement rules of the Trash (spec §8), shared by <c>TrashService</c> (trash, restore, purge), Import
/// review's Restore now, and start-up repair and the library check: the DB step of a restore, the pixel-hash row's
/// hand-over between files with the same pixels, and the idempotent moves that put a file where its row says. The DB is
/// the truth and the files follow (spec §9.2).
/// <para>
/// One pixel-hash row names a holder (<see cref="KnownHashesRepository.UpsertUnlessHeld"/>), and <c>same_pixels</c> rows
/// name that holder too. When the holder is trashed or purged, the rows go to the oldest live file with the same pixels, if
/// there is one; a restored file takes them back only when no live file holds them.
/// </para>
/// </summary>
internal static class TrashPlacement
{
    private const string Live = "status IN ('inbox', 'archived') AND storage = 'store'";

    internal const string HandOverSql = """
        UPDATE known_hashes SET file_id=$to
         WHERE file_id=$from AND (status='same_pixels' OR (algo='pixel' AND hash=$px AND status='in_library'))
        """;

    /// <summary>
    /// Before a trash or restore commits for a row whose file is in none of its places: the files folder must be proven to be
    /// the library's (<see cref="LibrarySession.ProveFilesRoot"/>), else the row would be changed for a file that is only away.
    /// </summary>
    /// <exception cref="FilesRootUnavailableException">Nothing was changed.</exception>
    internal static void RequireFileOrProof(LibrarySession session, long fileId, LibraryLayout layout)
    {
        FileRow? row;
        using (var c = session.Db.OpenReader()) row = FilesRepository.GetById(c, null, fileId);
        if (row is not null && !FilesRootProbe.IsThere(session.Files, layout, row.Sha256, row.Ext) && !session.ProveFilesRoot())
            throw new FilesRootUnavailableException();
    }

    /// <summary>
    /// The DB step of a restore, in the caller's writer transaction: a trashed <paramref name="row"/> gets its
    /// <c>restore_status</c> back (clearing it and <c>trashed_at</c>) and takes its pixel-hash row back unless a live file
    /// holds it. A row that is not trashed (restored meanwhile) is left as it is. The caller then hits
    /// <see cref="CrashPoint.RestoreAfterDb"/> and puts the file in place (<see cref="PlaceFile(LibrarySession, long)"/>),
    /// holding the <see cref="MaintenanceGate"/> shared throughout, as <c>TrashService.RestoreAsync</c> does.
    /// </summary>
    internal static void RestoreRow(SqliteConnection c, SqliteTransaction tx, FileRow row, long now)
    {
        if (row.Status != "trashed") return;
        FilesRepository.SetStatus(c, tx, row.Id, row.RestoreStatus ?? "inbox", null, null, now);
        if (row.PixelHash is { } px) TakePixelRowIfUnheld(c, tx, row.Id, px, now);
    }

    internal static long? PixelHolder(SqliteConnection c, SqliteTransaction tx, Hash256 px) =>
        KnownHashesRepository.Get(c, tx, HashAlgo.Pixel, px.ToArray()) is { Status: KnownHashStatus.InLibrary, FileId: long holder } ? holder : null;

    /// <summary>The oldest live file other than <paramref name="fileId"/> with these pixels (<c>ix_files_pixel</c>), or null.</summary>
    internal static long? LiveTwin(SqliteConnection c, SqliteTransaction tx, Hash256 px, long fileId)
    {
        using var cmd = c.Cmd($"SELECT id FROM files WHERE pixel_hash=$px AND id<>$id AND {Live} ORDER BY id LIMIT 1", tx)
            .P("$px", px.ToArray()).P("$id", fileId);
        return cmd.ExecuteScalar() is long id ? id : null;
    }

    internal static bool IsLive(SqliteConnection c, SqliteTransaction tx, long fileId)
    {
        using var cmd = c.Cmd($"SELECT count(*) FROM files WHERE id=$id AND {Live}", tx).P("$id", fileId);
        return (long)cmd.ExecuteScalar()! > 0;
    }

    /// <summary>The pixel-hash row of <paramref name="px"/>, when <paramref name="from"/> holds it, and every <c>same_pixels</c> row naming <paramref name="from"/> go to <paramref name="to"/>.</summary>
    internal static void HandOver(SqliteConnection c, SqliteTransaction tx, long from, long to, Hash256 px)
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
    internal static StagedPlacement PlaceStaged(LibrarySession session, string stagedPath, Hash256 sha, string ext,
        bool keepDuplicate = false)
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
            if (!moved && keepDuplicate) return StagedPlacement.AlreadyInPlace;
            Move(session.Files, stagedPath, target, row);
            return moved ? StagedPlacement.Moved : StagedPlacement.AlreadyInPlace;
        }
    }

    /// <summary>
    /// For a new copy of a row's bytes (an import's staged one): when the row with these bytes has no file where its status
    /// says, the copy becomes that file, under the row's extension, and this returns true. It returns false, touching
    /// nothing, when no row has these bytes, a file is there, or the copy is gone. Same caller rules as
    /// <see cref="PlaceFile(LibrarySession, long)"/>.
    /// </summary>
    /// <exception cref="IOException">The move failed; the copy stays where it is.</exception>
    internal static bool PlaceCopyIfMissing(LibrarySession session, string copyPath, Hash256 sha)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (session.TrashMoves)
        {
            FileRow? row;
            using (var c = session.Db.OpenReader()) row = FilesRepository.GetBySha(c, null, sha);
            if (row is null) return false;
            var layout = session.Layout;
            var target = row.Status == "trashed" ? layout.TrashPath(row.Sha256, row.Ext) : layout.StoredPath(row.Sha256, row.Ext);
            if (session.Files.Exists(target) || !session.Files.Exists(copyPath)) return false;
            session.Files.MoveAtomic(copyPath, target);
            return true;
        }
    }

    /// <summary>
    /// For a copy of a row's bytes that an Import review item holds and is about to drop, under any extension. The row's own
    /// file counts only when it verifies (size, then SHA-256) where its status says (the store, or <c>.trash</c> when
    /// trashed). Without a file there the copy becomes that file, under the row's extension; over a damaged one it does so
    /// only when the copy verifies, the damaged file being set aside and removed once the copy is in place. It touches
    /// nothing when no row has these bytes, the row's file verifies, or the copy is gone: the copy is not needed. Hashes
    /// files: never on the UI thread. Same caller rules as <see cref="PlaceFile(LibrarySession, long)"/>, including the
    /// maintenance gate.
    /// </summary>
    /// <exception cref="HeldCopyKeptException">The copy is needed (or that cannot be told) and could not be put in place;
    /// both files stay.</exception>
    internal static HeldCopyUse PlaceCopyIfNeeded(LibrarySession session, string copyPath, Hash256 sha)
    {
        ArgumentNullException.ThrowIfNull(session);
        var files = session.Files;
        lock (session.TrashMoves)
        {
            FileRow? row;
            using (var c = session.Db.OpenReader()) row = FilesRepository.GetBySha(c, null, sha);
            if (row is null || !files.Exists(copyPath)) return HeldCopyUse.NotNeeded;
            var layout = session.Layout;
            var target = row.Status == "trashed" ? layout.TrashPath(row.Sha256, row.Ext) : layout.StoredPath(row.Sha256, row.Ext);
            try
            {
                if (!files.Exists(target))
                {
                    files.MoveAtomic(copyPath, target);
                    return HeldCopyUse.Placed;
                }

                if (Verifies(files, target, row)) return HeldCopyUse.NotNeeded;
                if (!Verifies(files, copyPath, row))
                    throw new HeldCopyKeptException($"Neither '{target}' nor the held copy '{copyPath}' holds the file's bytes; both are kept.");
                var aside = $"{target}.damaged-{Guid.NewGuid():N}";
                files.MoveAtomic(target, aside);
                try
                {
                    files.MoveAtomic(copyPath, target);
                }
                catch
                {
                    files.MoveAtomic(aside, target);
                    throw;
                }

                try
                {
                    files.Delete(aside);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning($"Import review: the damaged '{aside}' stays: {e.Message}");
                }

                return HeldCopyUse.Replaced;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && e is not HeldCopyKeptException)
            {
                throw new HeldCopyKeptException($"The held copy '{copyPath}' could not be put at '{target}': {e.Message}", e);
            }
        }
    }

    private static bool Verifies(IFileStore files, string path, FileRow row) =>
        files.Stat(path) is { } stat && stat.Size == row.Size && Sha256Of(files, path) == row.Sha256;

    /// <summary><see cref="PlaceFile(LibrarySession, long)"/> with the caller's <paramref name="layout"/> snapshot.</summary>
    internal static void PlaceFile(LibrarySession s, long fileId, LibraryLayout layout)
    {
        lock (s.TrashMoves)
        {
            FileRow? row;
            using (var c = s.Db.OpenReader()) row = FilesRepository.GetById(c, null, fileId);
            if (row is not null) PlaceLocked(s.Files, row, layout);
        }
    }

    /// <summary><see cref="PlaceFile(LibrarySession, long)"/> for a row read under <see cref="LibrarySession.TrashMoves"/>, which the caller holds.</summary>
    internal static void PlaceLocked(IFileStore files, FileRow row, LibraryLayout layout)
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

    /// <summary>What <see cref="PlaceCopyIfNeeded"/> did with a held copy: left it, or made it the row's missing or damaged file.</summary>
    internal enum HeldCopyUse { NotNeeded, Placed, Replaced }

    /// <summary>What <see cref="PlaceStaged"/> did: nothing (no row), moved the staged file into place, or deleted it because the row's file was already there.</summary>
    internal enum StagedPlacement { NoRow, Moved, AlreadyInPlace }
}

/// <summary>
/// A held copy is the only good copy of a library file, or may be, and could not be put in its place: it is kept, and so is
/// what is in the library.
/// </summary>
public sealed class HeldCopyKeptException : IOException
{
    public HeldCopyKeptException()
    {
    }

    public HeldCopyKeptException(string message)
        : base(message)
    {
    }

    public HeldCopyKeptException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
