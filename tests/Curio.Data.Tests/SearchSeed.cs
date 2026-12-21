using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Curio.Data.Sql;

namespace Curio.Data.Tests;

/// <summary>The columns of one seeded <c>files</c> row; <see cref="SearchSeed.Insert"/> fills defaults, the test's lambda overrides them.</summary>
public sealed class SeedFile
{
    public byte[] Sha256 { get; set; } = RandomNumberGenerator.GetBytes(32);
    public byte[] Md5 { get; set; } = RandomNumberGenerator.GetBytes(16);
    public byte[]? PixelHash { get; set; }
    public string Mime { get; set; } = "image/png";
    public string Ext { get; set; } = "png";
    public long? Width { get; set; } = 100;
    public long? Height { get; set; } = 100;
    public long? DurationMs { get; set; }
    public long? FrameCount { get; set; }
    public long Size { get; set; } = 1_000;
    public string Status { get; set; } = "inbox";
    public string Storage { get; set; } = "store";
    public long ImportedAt { get; set; }

    /// <summary>Arrival names (<c>file_names</c> rows with source <c>import</c>).</summary>
    public List<string> Names { get; } = [];
}

/// <summary>Seeds <c>files</c>, <c>file_names</c> and <c>known_hashes</c> rows directly, for search tests.</summary>
public static class SearchSeed
{
    private static long _imported = 1_000_000;

    /// <summary>Inserts one file (<c>image/png</c>, 100×100, 1,000 bytes, inbox, <c>imported_at</c> increasing per call) and returns its id.</summary>
    public static long Insert(SqliteDatabase db, Action<SeedFile>? edit = null) => InsertMany(db, 1, (f, _) => edit?.Invoke(f))[0];

    /// <summary>Inserts <paramref name="count"/> files in one transaction; <paramref name="edit"/> gets each file and its index.</summary>
    public static IReadOnlyList<long> InsertMany(SqliteDatabase db, int count, Action<SeedFile, int> edit)
    {
        var ids = new List<long>(count);
        db.Writer.RunAsync((c, tx) =>
        {
            for (var i = 0; i < count; i++)
            {
                var f = new SeedFile { ImportedAt = Interlocked.Increment(ref _imported) };
                edit(f, i);
                ids.Add(InsertRow(c, tx, f));
            }

            return 0;
        }).GetAwaiter().GetResult();
        return ids;
    }

    private static long InsertRow(SqliteConnection c, SqliteTransaction tx, SeedFile f)
    {
        long id;
        using (var cmd = c.Cmd("""
            INSERT INTO files(sha256, storage, ext, md5, size, mime, width, height, duration_ms, frame_count, pixel_hash, status, imported_at, modified_at, disk_mtime)
            VALUES($sha, $storage, $ext, $md5, $size, $mime, $w, $h, $d, $fc, $px, $st, $imp, $imp, $imp) RETURNING id
            """, tx)
            .P("$sha", f.Sha256).P("$storage", f.Storage).P("$ext", f.Ext).P("$md5", f.Md5).P("$size", f.Size).P("$mime", f.Mime).P("$w", f.Width).P("$h", f.Height)
            .P("$d", f.DurationMs).P("$fc", f.FrameCount).P("$px", f.PixelHash).P("$st", f.Status).P("$imp", f.ImportedAt))
            id = (long)cmd.ExecuteScalar()!;

        foreach (var name in f.Names)
        {
            using var cmd = c.Cmd("INSERT INTO file_names(file_id, name, source, first_seen) VALUES($f, $n, 'import', 0)", tx)
                .P("$f", id).P("$n", name);
            cmd.ExecuteNonQuery();
        }

        return id;
    }

    /// <summary>Writes a <c>known_hashes</c> row as given (replacing one with the same algo and hash).</summary>
    public static void KnownHash(SqliteDatabase db, string algo, byte[] hash, string status, long? fileId, long? replacedBy, long? changedAt) =>
        db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd("""
                INSERT OR REPLACE INTO known_hashes(algo, hash, status, file_id, replaced_by_file_id, first_seen, status_changed_at)
                VALUES($a, $h, $s, $f, $rb, 0, $at)
                """, tx).P("$a", algo).P("$h", hash).P("$s", status).P("$f", fileId).P("$rb", replacedBy).P("$at", changedAt);
            return cmd.ExecuteNonQuery();
        }).GetAwaiter().GetResult();
}
