using System.Globalization;
using Microsoft.Data.Sqlite;
using NetVips;
using Curio.Core.Hashing;
using Curio.Core.Library;
using Curio.Core.Search;
using Curio.Core.Thumbs;
using Curio.Core.Time;
using Curio.Data.Library;
using Curio.Data.Search;
using Curio.Media.Files;

namespace Curio.Data.Tests.Performance;

/// <summary>
/// Writes a large library for the M1 benchmarks straight into the database (no import, no decode): <c>files</c>,
/// <c>file_names</c> (with the FTS index, by its triggers) and <c>known_hashes</c> rows in transactions of 10,000 files,
/// <c>t256</c> thumbnails for the first screen, and one daily backup two days old, so that a new one is due.
/// <para>
/// Mix: 62% JPEG, 20% PNG, 6% WebP, 4% GIF (half animated), 8% MP4/WebM video; 30% Inbox, 65% Archived, 5% Trash.
/// <c>imported_at</c> rises with the id, so the highest ids are the newest (the first screen).
/// </para>
/// </summary>
public static class SyntheticLibrary
{
    /// <summary>Thumbnails are stored for this many files at the head of the default (newest first) Inbox and All views.</summary>
    public const int Thumbnails = 200;

    private const long TwoDaysMs = 2L * 24 * 3600 * 1000;

    private static readonly string[] Words =
        ["holiday", "beach", "birthday", "garden", "city", "snow", "portrait", "sunset", "concert", "kitchen", "forest", "harbour"];

    private static readonly (int W, int H)[] Sizes =
        [(640, 480), (800, 600), (1024, 768), (1280, 720), (1920, 1080), (3024, 4032), (4000, 3000), (6000, 4000), (480, 854)];

    public static Task<string> CreateAsync(string folder, int files, int seed) => CreateAsync(folder, files, seed, storedFiles: false);

    /// <param name="folder">Empty or missing; becomes the library folder.</param>
    /// <param name="storedFiles">
    /// False: only the files the files-folder probe samples exist (sparse, of the recorded size), so the library opens as
    /// available. True: every file exists, so that the start-up check finds nothing missing.
    /// </param>
    public static async Task<string> CreateAsync(string folder, int files, int seed, bool storedFiles)
    {
        var past = new PastClock(SystemClock.Instance.NowMs - TwoDaysMs);
        var fileStore = new FileStore();
        LibraryLayout layout;
        await using (var created = await LibrarySession.CreateAsync(folder, past, fileStore))
        {
            layout = created.Layout;
        }

        // The rows the files-folder probe samples (FilesRootProbe: every (files / 16)th of the ids in order).
        var sampled = new HashSet<long>(Enumerable.Range(0, 16).Select(i => 1 + i * (long)Math.Max(1, files / 16)));
        WriteRows(layout, files, seed, past.NowMs, id => storedFiles || sampled.Contains(id));

        await using (var session = await LibrarySession.OpenAsync(folder, past, fileStore))
        {
            await WriteThumbsAsync(session);
            await session.Backups.CreateAsync("daily");
        }

        return folder;
    }

    private static void WriteRows(LibraryLayout layout, int files, int seed, long newestMs, Func<long, bool> store)
    {
        var random = new Random(seed);
        var shards = new HashSet<string>(StringComparer.Ordinal);
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = layout.LibraryDb, Pooling = false }.ToString());
        c.Open();
        Run(c, "PRAGMA synchronous=OFF");
        Run(c, "PRAGMA cache_size=-262144");
        Run(c, "PRAGMA foreign_keys=OFF");

        using var file = Command(c, """
            INSERT INTO files(id, sha256, ext, md5, size, mime, width, height, duration_ms, frame_count, has_audio, phash, pixel_hash,
                              pixel_hash_decoder, status, trashed_at, imported_at, modified_at, disk_mtime)
            VALUES($id, $sha, $ext, $md5, $size, $mime, $w, $h, $d, $fc, $audio, $phash, $px, $dec, $st, $trashed, $imp, $imp, $imp)
            """, "$id", "$sha", "$ext", "$md5", "$size", "$mime", "$w", "$h", "$d", "$fc", "$audio", "$phash", "$px", "$dec", "$st", "$trashed", "$imp");
        using var name = Command(c, "INSERT INTO file_names(file_id, name, source, first_seen) VALUES($f, $n, 'import', $at)", "$f", "$n", "$at");
        using var known = Command(c,
            "INSERT INTO known_hashes(algo, hash, status, file_id, phash, first_seen, status_changed_at) VALUES($a, $h, 'in_library', $f, $p, $at, $at)",
            "$a", "$h", "$f", "$p", "$at");

        // The indexes and the FTS triggers are taken off for the insert and made again after it: the same schema, several times
        // faster. The indexes come out freshly built (compact), which a library filled by imports would not be.
        var later = Schema(c, "type IN ('index', 'trigger') AND sql IS NOT NULL AND tbl_name IN ('files', 'file_names', 'known_hashes')");
        foreach (var (type, objectName, _) in later) Run(c, $"DROP {type} \"{objectName}\"");

        SqliteTransaction? tx = null;
        for (var id = 1L; id <= files; id++)
        {
            if (tx is null)
            {
                tx = c.BeginTransaction();
                file.Transaction = name.Transaction = known.Transaction = tx;
            }

            var sha = Bytes(random, 32);
            var md5 = Bytes(random, 16);
            var kind = random.Next(100);
            var (mime, ext) = kind switch
            {
                < 62 => ("image/jpeg", "jpg"),
                < 82 => ("image/png", "png"),
                < 88 => ("image/webp", "webp"),
                < 92 => ("image/gif", "gif"),
                < 98 => ("video/mp4", "mp4"),
                _ => ("video/webm", "webm"),
            };
            var video = mime.StartsWith("video/", StringComparison.Ordinal);
            var frames = video ? random.Next(100, 9_000) : ext == "gif" && kind % 2 == 0 ? random.Next(2, 120) : 1;
            long? duration = video ? random.Next(500, 1_800_000) : null;
            var (w, h) = Sizes[random.Next(Sizes.Length)];
            var size = (long)Math.Exp(Math.Log(5_000) + random.NextDouble() * (Math.Log(20_000_000) - Math.Log(5_000)));
            var roll = random.Next(100);
            var status = roll < 30 ? "inbox" : roll < 95 ? "archived" : "trashed";
            var imported = newestMs - (files - id) * 1_000;
            var phash = random.NextInt64(long.MinValue, long.MaxValue);
            var pixel = video ? null : Bytes(random, 32);

            Set(file, id, sha, ext, md5, size, mime, w, h, duration, frames, video ? 1 : null, phash, pixel,
                pixel is null ? null : "libvips/8", status, status == "trashed" ? imported : null, imported);
            file.ExecuteNonQuery();

            var stem = random.Next(3) == 0
                ? string.Create(CultureInfo.InvariantCulture, $"{Words[random.Next(Words.Length)]} {Words[random.Next(Words.Length)]} {id}")
                : string.Create(CultureInfo.InvariantCulture, $"IMG_{20_200_000 + random.Next(60_000)}_{id:D6}");
            Set(name, id, stem + "." + ext, imported);
            name.ExecuteNonQuery();

            Set(known, "sha256", sha, id, phash, imported);
            known.ExecuteNonQuery();
            Set(known, "md5", md5, id, null, imported);
            known.ExecuteNonQuery();
            if (pixel is not null)
            {
                Set(known, "pixel", pixel, id, null, imported);
                known.ExecuteNonQuery();
            }

            if (store(id)) Store(layout, Hash256.FromBytes(sha), ext, size, imported, status == "trashed", shards);

            if (id % 10_000 == 0 || id == files)
            {
                tx.Commit();
                tx.Dispose();
                tx = null;
            }
        }

        foreach (var (_, _, sql) in later) Run(c, sql);
        Run(c, "INSERT INTO file_names_fts(file_names_fts) VALUES('rebuild')");
    }

    private static List<(string Type, string Name, string Sql)> Schema(SqliteConnection c, string where)
    {
        var found = new List<(string, string, string)>();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT type, name, sql FROM sqlite_master WHERE " + where;
        using var r = cmd.ExecuteReader();
        while (r.Read()) found.Add((r.GetString(0), r.GetString(1), r.GetString(2)));
        return found;
    }

    /// <summary>A sparse file of the recorded size and last-write time: the start-up check then does not hash it.</summary>
    private static void Store(LibraryLayout layout, Hash256 sha, string ext, long size, long mtimeMs, bool trashed, HashSet<string> shards)
    {
        var path = trashed ? layout.TrashPath(sha, ext) : layout.StoredPath(sha, ext);
        var directory = Path.GetDirectoryName(path)!;
        if (shards.Add(directory)) Directory.CreateDirectory(directory);
        using var handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write);
        RandomAccess.SetLength(handle, size);
        File.SetLastWriteTimeUtc(handle, DateTimeOffset.FromUnixTimeMilliseconds(mtimeMs).UtcDateTime);
    }

    private static async Task WriteThumbsAsync(LibrarySession session)
    {
        var engine = new SearchEngine(session.Db);
        var ids = new HashSet<long>();
        foreach (var view in new[] { LibraryView.Inbox, LibraryView.All })
        {
            await foreach (var chunk in engine.StreamIdsAsync(new SearchRequest(null, view, SortOrder.Default), CancellationToken.None))
            {
                ids.UnionWith(chunk.Take(Thumbnails));
                break;
            }
        }

        // A few different noisy pictures: a solid colour would decode far faster than a photo.
        var pictures = Enumerable.Range(1, 8).Select(Picture).ToArray();
        var i = 0;
        foreach (var id in ids)
        {
            Hash256 sha;
            using (var c = session.Db.OpenReader())
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT sha256 FROM files WHERE id = $id";
                cmd.Parameters.AddWithValue("$id", id);
                sha = Hash256.FromBytes((byte[])cmd.ExecuteScalar()!);
            }

            await session.Thumbs.PutAsync(id, ThumbKind.T256, pictures[i++ % pictures.Length], ThumbSpec.SourceKey(sha, null));
        }
    }

    // Mostly magenta (a benchmark that looks at the screen can tell it from the app's own colours) with noise on top.
    private static EncodedThumb Picture(int seed)
    {
        using var noise = Image.Gaussnoise(256, 192, sigma: 25, mean: 0, seed: seed);
        using var zero = Image.Black(256, 192, bands: 3);
        using var colour = zero + new double[] { 230, 30, 200 };
        using var mixed = colour + noise;
        using var bytes = mixed.Cast(Enums.BandFormat.Uchar);
        using var srgb = bytes.Copy(interpretation: Enums.Interpretation.Srgb);
        return new EncodedThumb(srgb.WriteToBuffer(".webp", new VOption { { "Q", ThumbSpec.WebpQuality } }), 256, 192);
    }

    private static byte[] Bytes(Random random, int count)
    {
        var bytes = new byte[count];
        random.NextBytes(bytes);
        return bytes;
    }

    private static void Run(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static SqliteCommand Command(SqliteConnection c, string sql, params string[] parameters)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var p in parameters) cmd.Parameters.Add(new SqliteParameter { ParameterName = p });
        return cmd;
    }

    private static void Set(SqliteCommand cmd, params object?[] values)
    {
        for (var i = 0; i < values.Length; i++) cmd.Parameters[i].Value = values[i] ?? DBNull.Value;
    }

    private sealed class PastClock(long now) : IClock
    {
        public long NowMs { get; } = now;
    }
}
