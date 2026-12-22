using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Data.Sql;

namespace Curio.Data.Repositories;

public static class KnownHashesRepository
{
    public static string ToDb(HashAlgo a) => a switch
    {
        HashAlgo.Sha256 => "sha256",
        HashAlgo.Md5 => "md5",
        HashAlgo.Pixel => "pixel",
        _ => throw new ArgumentOutOfRangeException(nameof(a), a, "Unknown hash algorithm."),
    };

    public static HashAlgo AlgoFromDb(string s) => s switch
    {
        "sha256" => HashAlgo.Sha256,
        "md5" => HashAlgo.Md5,
        "pixel" => HashAlgo.Pixel,
        _ => throw new InvalidDataException($"Unknown known_hashes algo '{s}' in the library database."),
    };

    public static string ToDb(KnownHashStatus s) => s switch
    {
        KnownHashStatus.InLibrary => "in_library",
        KnownHashStatus.Replaced => "replaced",
        KnownHashStatus.SamePixels => "same_pixels",
        KnownHashStatus.Deleted => "deleted",
        KnownHashStatus.Ignored => "ignored",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Unknown known-hash status."),
    };

    public static KnownHashStatus StatusFromDb(string s) => s switch
    {
        "in_library" => KnownHashStatus.InLibrary,
        "replaced" => KnownHashStatus.Replaced,
        "same_pixels" => KnownHashStatus.SamePixels,
        "deleted" => KnownHashStatus.Deleted,
        "ignored" => KnownHashStatus.Ignored,
        _ => throw new InvalidDataException($"Unknown known_hashes status '{s}' in the library database."),
    };

    public static KnownHash? Get(SqliteConnection c, SqliteTransaction? tx, HashAlgo algo, ReadOnlySpan<byte> hash)
    {
        using var cmd = c.Cmd("SELECT status, file_id, replaced_by_file_id, phash, do_not_reimport FROM known_hashes WHERE algo=$a AND hash=$h", tx)
            .P("$a", ToDb(algo)).P("$h", hash.ToArray());
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        var ph = r.GetInt64OrNull(3);
        return new KnownHash(algo, hash.ToArray(), StatusFromDb(r.GetString(0)), r.GetInt64OrNull(1), r.GetInt64OrNull(2),
            ph is null ? null : unchecked((ulong)ph.Value), r.GetInt64(4) == 1);
    }

    private const string UpsertSql = """
        INSERT INTO known_hashes(algo, hash, status, file_id, replaced_by_file_id, phash, do_not_reimport, first_seen, status_changed_at)
        VALUES($a, $h, $s, $f, $rb, $ph, $dn, $first, $now)
        ON CONFLICT(algo, hash) DO UPDATE SET status=excluded.status, file_id=excluded.file_id,
            replaced_by_file_id=excluded.replaced_by_file_id, phash=coalesce(excluded.phash, known_hashes.phash),
            do_not_reimport=excluded.do_not_reimport,
            status_changed_at=CASE WHEN known_hashes.status IS excluded.status THEN known_hashes.status_changed_at ELSE excluded.status_changed_at END
        """;

    /// <summary>
    /// Inserts or updates by (algo, hash). An update keeps <c>first_seen</c> and an existing pHash when the new one is null.
    /// <c>status_changed_at</c> is <paramref name="nowMs"/> for an insert or a new status; an update that keeps the status keeps the old time.
    /// </summary>
    public static void Upsert(SqliteConnection c, SqliteTransaction? tx, KnownHash k, long nowMs) => Write(c, tx, k, nowMs, UpsertSql);

    /// <summary>
    /// <see cref="Upsert"/>, except that a row naming a live holder (<c>in_library</c> with a file id) is left as it is. For a
    /// hash several files may carry (the pixel hash: <c>files.pixel_hash</c> is not unique, but one row names its holder), so
    /// a new file never takes it from the file that holds it.
    /// </summary>
    /// <param name="firstSeenMs">
    /// The <c>first_seen</c> of a row this call inserts, when it is older than <paramref name="nowMs"/> (a row that replaces
    /// an older one for the same file); an update keeps the row's own. <c>status_changed_at</c> is always <paramref name="nowMs"/>.
    /// </param>
    public static void UpsertUnlessHeld(SqliteConnection c, SqliteTransaction? tx, KnownHash k, long nowMs, long? firstSeenMs = null) =>
        Write(c, tx, k, nowMs, UpsertSql + "\nWHERE known_hashes.status <> 'in_library' OR known_hashes.file_id IS NULL", firstSeenMs);

    /// <summary>
    /// <see cref="Upsert"/> for the MD5 row <paramref name="k"/> of the bytes <paramref name="sha256"/>, except that a row
    /// recorded for other bytes is kept as it is and the clash is traced (spec §4: an MD5 collision with a different SHA-256,
    /// only possible adversarially, keeps the first row, so <c>md5:</c> still finds its file and its purge still forgets it).
    /// A row is other bytes' when it is a file's own MD5 (<c>in_library</c>) and that file has another SHA-256, or the MD5 of
    /// other bytes with a file's pixels (<c>same_pixels</c>) while <paramref name="sha256"/> is not known as <c>same_pixels</c>
    /// of that file. A row that names no file (<c>deleted</c>, <c>ignored</c>, <c>replaced</c>) is updated as by
    /// <see cref="Upsert"/>. Call it before the SHA-256 row of these bytes is written: a <c>same_pixels</c> SHA-256 taken over
    /// by a file of its own takes its MD5 row along.
    /// </summary>
    /// <returns>False when the existing row was kept.</returns>
    public static bool UpsertMd5(SqliteConnection c, SqliteTransaction? tx, KnownHash k, Hash256 sha256, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(k);
        if (k.Algo != HashAlgo.Md5) throw new ArgumentException("Not an MD5 row.", nameof(k));
        if (Get(c, tx, HashAlgo.Md5, k.Hash) is { FileId: long other } first && IsOtherBytes(c, tx, first.Status, other, sha256))
        {
            Trace.TraceWarning($"MD5 {Convert.ToHexStringLower(k.Hash)} of SHA-256 {sha256.ToHex()} is already recorded for other bytes of file {other} " +
                               "(an MD5 collision): the first row is kept.");
            return false;
        }

        Upsert(c, tx, k, nowMs);
        return true;
    }

    private static bool IsOtherBytes(SqliteConnection c, SqliteTransaction? tx, KnownHashStatus status, long fileId, Hash256 sha256) => status switch
    {
        KnownHashStatus.InLibrary => FilesRepository.GetById(c, tx, fileId) is { } row && row.Sha256 != sha256,
        KnownHashStatus.SamePixels => Get(c, tx, HashAlgo.Sha256, sha256.ToArray()) is not { Status: KnownHashStatus.SamePixels, FileId: long f } || f != fileId,
        _ => false,
    };

    private static void Write(SqliteConnection c, SqliteTransaction? tx, KnownHash k, long nowMs, string sql, long? firstSeenMs = null)
    {
        using var cmd = c.Cmd(sql, tx)
            .P("$a", ToDb(k.Algo)).P("$h", k.Hash).P("$s", ToDb(k.Status)).P("$f", k.FileId).P("$rb", k.ReplacedByFileId)
            .P("$ph", k.PHash is null ? null : unchecked((long)k.PHash.Value)).P("$dn", k.DoNotReimport ? 1 : 0).P("$first", firstSeenMs ?? nowMs).P("$now", nowMs);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Streams every pHash the near-match index needs, in the shape <c>HammingIndex.Load</c> takes: stored files
    /// (<c>in_library</c> sha256 rows with a file id) as file entries; <c>deleted</c> and <c>ignored</c> (skipped in Import
    /// review) sha256 rows and pending Import-review newcomers as hash-only entries, so look-alikes of deleted or skipped
    /// files are held (M1b decision 2; exact skipped bytes still end Skipped at the known-SHA step). The caller must keep the connection open while enumerating.
    /// </summary>
    public static IEnumerable<(ulong PHash, PHashRef Ref)> LoadPHashes(SqliteConnection c)
    {
        using var cmd = c.Cmd("""
            SELECT phash, CASE status WHEN 'in_library' THEN file_id END, hash FROM known_hashes
             WHERE algo='sha256' AND phash IS NOT NULL
               AND ((status='in_library' AND file_id IS NOT NULL) OR status IN ('deleted','ignored'))
            UNION ALL
            SELECT phash, NULL, sha256 FROM import_review WHERE phash IS NOT NULL
            """);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var ph = unchecked((ulong)r.GetInt64(0));
            if (!r.IsDBNull(1))
            {
                yield return (ph, new PHashRef(r.GetInt64(1), null));
                continue;
            }

            yield return (ph, new PHashRef(null, Hash256.FromBytes(r.GetBlobOrNull(2)!)));
        }
    }
}
