using System.Globalization;
using Microsoft.Data.Sqlite;
using NetVips;
using SQLitePCL;
using Curio.Core.Hashing;
using Curio.Core.Library;
using Curio.Core.Search;
using Curio.Core.Tags;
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
    /// <param name="tags">
    /// Also tags and ratings (<see cref="SyntheticTags"/>): 100,000 tags, 30 a file, a parent with 200 children, 10% rated.
    /// </param>
    /// <param name="folders">Also folders with files in them (<see cref="SyntheticFolders"/>).</param>
    public static async Task<string> CreateAsync(string folder, int files, int seed, bool storedFiles, bool tags = false, bool folders = false)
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
        if (tags) SyntheticTags.Write(layout, files, seed, past.NowMs);
        if (folders) SyntheticFolders.Write(layout, files, seed, past.NowMs);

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

/// <summary>
/// The tags of the <see cref="SyntheticLibrary"/> option, written straight into the database: <see cref="Tags"/> tags,
/// exactly <see cref="PerFile"/> distinct tags on every file (15 million rows at 500,000 files), 10% of the files rated.
/// <list type="bullet">
/// <item>Named tags of a known size, spread at random: <c>everywhere</c> (every file), <c>common1</c>…<c>common3</c>,
/// <c>mid</c>, <c>medium</c>, <c>rare</c> and <c>spread1000</c>…<c>spread100000</c>.</item>
/// <item><c>far1000</c>…<c>far100000</c>: on exactly that many of the oldest files (the lowest ids), so every match is at
/// the far end of the newest-first order.</item>
/// <item><c>parent200</c> with 200 children and <c>parent20</c> with 20 (parent rules; each child on some files).</item>
/// <item>All other tags share the rest of the 30 with a skewed (Zipf-Mandelbrot) spread; general, artist, character,
/// series and meta, about 5% of the names Japanese.</item>
/// <item>Every 5,000th file is 12,000 wide (<c>width:&gt;10000</c>: 100 files).</item>
/// </list>
/// </summary>
public static class SyntheticTags
{
    public const int Tags = 100_000;
    public const int PerFile = 30;

    /// <summary>The sizes of the <c>spreadN</c> and <c>farN</c> tags: the table the search constants are set from.</summary>
    public static readonly int[] Sizes = [1_000, 5_000, 10_000, 20_000, 50_000, 60_000, 100_000];

    public static readonly (string Name, int Files)[] Named =
        [("everywhere", int.MaxValue), ("common1", 200_000), ("common2", 150_000), ("common3", 125_000), ("mid", 100_000), ("medium", 20_000), ("rare", 300)];

    private static readonly string[] Adjectives =
        ["blue", "black", "blonde", "brown", "blunt", "blurry", "red", "green", "white", "silver", "pink", "purple", "golden",
         "long", "short", "big", "small", "open", "closed", "school", "military", "maid", "striped", "plaid", "floral", "torn",
         "wet", "bare", "frilled", "hooded", "twin", "side", "high", "low", "looking", "holding", "sitting", "standing", "lying", "night"];

    private static readonly string[] Nouns =
        ["eyes", "hair", "sky", "dress", "skirt", "shirt", "ribbon", "bow", "hat", "ears", "tail", "wings", "gloves", "boots",
         "socks", "legs", "mouth", "smile", "background", "flower", "tree", "water", "cloud", "star", "moon", "sword", "gun",
         "book", "cup", "chair", "window", "door", "bed", "car", "cat", "dog", "bird", "fish", "apple", "cake", "bag",
         "glasses", "earrings", "necklace", "jacket", "coat", "scarf", "belt", "uniform", "swimsuit"];

    private static readonly string[] JapaneseFirst =
        ["少女", "青い", "黒い", "赤い", "白い", "長い", "短い", "大きい", "小さい", "金色の", "銀色の", "夜の", "夏の", "冬の", "制服の", "水着の", "笑顔の", "眼鏡の", "猫耳", "着物の"];

    private static readonly string[] JapaneseSecond =
        ["少女", "髪", "瞳", "空", "服", "帽子", "耳", "尻尾", "翼", "花", "木", "海", "雲", "星", "月", "剣", "本", "窓", "猫", "犬"];

    public static void Write(LibraryLayout layout, int files, int seed, long newestMs)
    {
        var random = new Random(seed + 1);
        var named = Named.Select(n => (n.Name, Files: Math.Min(n.Files, files))).ToList();
        named.AddRange(Sizes.Select(n => ($"spread{n}", n)));
        var farFrom = named.Count;
        named.AddRange(Sizes.Select(n => ($"far{n}", n)));
        var parent200 = named.Count;
        named.Add(("parent200", 0));
        named.Add(("parent20", 0));
        var children = named.Count;
        named.AddRange(Enumerable.Range(0, 200).Select(i => ($"child{i:D3}", 750)));
        named.AddRange(Enumerable.Range(0, 20).Select(i => ($"other{i:D2}", 1_000)));
        var tail = named.Count;

        // Which tags each file has, PerFile slots a file (tag indexes from 0; the id is one more).
        var given = new int[files * PerFile];
        var count = new byte[files];
        void Give(int file, int tag) => given[file * PerFile + count[file]++] = tag;
        for (var tag = 0; tag < tail; tag++)
        {
            var wanted = named[tag].Files;
            if (tag >= farFrom && tag < parent200)
            {
                for (var f = 0; f < wanted; f++) Give(f, tag);
                continue;
            }

            for (var f = 0; wanted > 0; f++)
            {
                if (random.Next(files - f) >= wanted) continue;
                Give(f, tag);
                wanted--;
            }
        }

        var total = new double[Tags - tail];
        var sum = 0.0;
        for (var rank = 0; rank < total.Length; rank++) total[rank] = sum += 1.0 / (rank + 10);
        for (var f = 0; f < files; f++)
        {
            var row = given.AsSpan(f * PerFile, PerFile);
            while (count[f] < PerFile)
            {
                var at = Array.BinarySearch(total, random.NextDouble() * sum);
                var tag = tail + Math.Min(at < 0 ? ~at : at, total.Length - 1);
                if (!row[..count[f]].Contains(tag)) Give(f, tag);
            }
        }

        // Turned into the files of each tag, in the order of the primary key.
        var start = new int[Tags + 1];
        foreach (var tag in given) start[tag + 1]++;
        for (var i = 0; i < Tags; i++) start[i + 1] += start[i];
        var next = start[..Tags];
        var byTag = new int[given.Length];
        for (var i = 0; i < given.Length; i++) byTag[next[given[i]]++] = i / PerFile + 1;

        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = layout.LibraryDb, Pooling = false }.ToString());
        c.Open();
        Run(c, "PRAGMA synchronous=OFF");
        Run(c, "PRAGMA cache_size=-524288");
        Run(c, "PRAGMA foreign_keys=OFF");
        var trashed = new bool[files + 1];
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT id FROM files WHERE status = 'trashed'";
            using var r = cmd.ExecuteReader();
            while (r.Read()) trashed[r.GetInt32(0)] = true;
        }

        var indexes = new List<(string Name, string Sql)>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT name, sql FROM sqlite_master WHERE name IN ('ix_file_tags_file', 'ix_files_tag_count', 'ix_files_rating')";
            using var r = cmd.ExecuteReader();
            while (r.Read()) indexes.Add((r.GetString(0), r.GetString(1)));
        }

        foreach (var index in indexes) Run(c, $"DROP INDEX {index.Name}");

        using (var tx = c.BeginTransaction())
        {
            using (var tag = c.CreateCommand())
            {
                tag.Transaction = tx;
                tag.CommandText = """
                    INSERT INTO tags(id, group_id, name, sort_key, display, file_count, last_used, created_at)
                    VALUES($id, $group, $name, $key, $name, $count, $used, $created)
                    """;
                foreach (var p in new[] { "$id", "$group", "$name", "$count", "$used", "$created", "$key" })
                    tag.Parameters.Add(new SqliteParameter { ParameterName = p });
                for (var i = 0; i < Tags; i++)
                {
                    var (group, name) = i < tail ? (1, named[i].Name) : Generated(i - tail);
                    var live = 0;
                    for (var at = start[i]; at < start[i + 1]; at++) live += trashed[byTag[at]] ? 0 : 1;
                    object used = random.Next(10) < 3 ? newestMs - random.Next(1_000_000_000) : DBNull.Value;
                    object[] values = [i + 1, group, name, live, used, newestMs - random.Next(1_000_000_000), TagName.SortKey(name)];
                    for (var p = 0; p < values.Length; p++) tag.Parameters[p].Value = values[p];
                    tag.ExecuteNonQuery();
                }
            }

            using (var rule = c.CreateCommand())
            {
                rule.Transaction = tx;
                rule.CommandText = $"""
                    INSERT INTO tag_parents(child_id, parent_id, created_at)
                    SELECT id, iif(id <= {children + 200}, {parent200 + 1}, {parent200 + 2}), 0 FROM tags
                     WHERE id > {children} AND id <= {tail}
                    """;
                rule.ExecuteNonQuery();
            }

            InsertRows(c, start, byTag);
            tx.Commit();
        }

        using (var tx = c.BeginTransaction())
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE files SET tag_count = $n, rating = $r WHERE id = $id";
            foreach (var p in new[] { "$n", "$r", "$id" }) cmd.Parameters.Add(new SqliteParameter { ParameterName = p });
            for (var f = 0; f < files; f++)
            {
                cmd.Parameters[0].Value = (int)count[f];
                cmd.Parameters[1].Value = random.Next(10) == 0 ? random.Next(4) : DBNull.Value;
                cmd.Parameters[2].Value = f + 1;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }

        Run(c, "UPDATE files SET width = 12000 WHERE id % 5000 = 2500");
        foreach (var index in indexes) Run(c, index.Sql);
        Run(c, "PRAGMA wal_checkpoint(TRUNCATE)");
    }

    // 15 million rows: the prepared statement is stepped directly, which costs a third of what SqliteCommand does.
    private static void InsertRows(SqliteConnection c, int[] start, int[] byTag)
    {
        Check(raw.sqlite3_prepare_v2(c.Handle, "INSERT INTO file_tags(tag_id, file_id, origin_id, added_at) VALUES(?1, ?2, 1, 0)", out var insert));
        using (insert)
        {
            for (var tag = 0; tag < Tags; tag++)
            {
                Check(raw.sqlite3_bind_int(insert, 1, tag + 1));
                for (var at = start[tag]; at < start[tag + 1]; at++)
                {
                    Check(raw.sqlite3_bind_int(insert, 2, byTag[at]));
                    if (raw.sqlite3_step(insert) != raw.SQLITE_DONE) throw new InvalidOperationException("The tag row was not inserted.");
                    Check(raw.sqlite3_reset(insert));
                }
            }
        }
    }

    // A name of its own for every i: 70% general, 10% artist, 10% character, 7% series, 3% meta; every 20th Japanese.
    private static (int Group, string Name) Generated(int i)
    {
        var group = (i % 100) switch { < 70 => 1, < 80 => 2, < 90 => 3, < 97 => 4, _ => 5 };
        var japanese = i % 20 == 7;
        var (first, second) = japanese ? (JapaneseFirst, JapaneseSecond) : (Adjectives, Nouns);
        var n = japanese ? i / 20 : i;
        var name = first[n % first.Length] + "_" + second[n / first.Length % second.Length];
        var round = n / (first.Length * second.Length);
        return (group, round == 0 ? name : name + "_" + round.ToString(CultureInfo.InvariantCulture));
    }

    private static void Run(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = 0;
        cmd.ExecuteNonQuery();
    }

    private static void Check(int rc)
    {
        if (rc != raw.SQLITE_OK) throw new InvalidOperationException($"SQLite error {rc}.");
    }
}
