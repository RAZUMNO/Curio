using System.Globalization;
using Microsoft.Data.Sqlite;
using Curio.Data.Library;
using Curio.Data.Migrations;
using Curio.Data.Sql;
using Curio.Media.Files;

namespace Curio.Data.Tests;

/// <summary>Migration 0004: the tag tables, their triggers and what an older library keeps.</summary>
public class TagSchemaTests
{
    private const string Prefix = "Curio.Data.Migrations.Library.";

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task Upgrades_from_every_earlier_version(int version)
    {
        using var tmp = new TempDir();
        List<string> before;
        using (var c = Connect(tmp.File("library.db")))
        {
            c.Open();
            foreach (var script in typeof(Migrator).Assembly.GetManifestResourceNames()
                         .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal))
                         .OrderBy(n => n, StringComparer.Ordinal).Take(version))
            {
                using var reader = new StreamReader(typeof(Migrator).Assembly.GetManifestResourceStream(script)!);
                c.Cmd(reader.ReadToEnd()).RunNonQuery();
            }

            c.Cmd($"PRAGMA user_version = {version}").RunNonQuery();
            c.Cmd("""
                INSERT INTO files(id, sha256, ext, md5, size, mime, width, height, imported_at, modified_at, disk_mtime)
                VALUES (7, randomblob(32), 'png', randomblob(16), 5, 'image/png', 3, 4, 11, 12, 13);
                INSERT INTO files(id, sha256, ext, md5, size, mime, status, restore_status, trashed_at, imported_at, modified_at, disk_mtime)
                VALUES (9, randomblob(32), 'jpg', randomblob(16), 6, 'image/jpeg', 'trashed', 'archived', 20, 14, 15, 16);
                INSERT INTO file_names(id, file_id, name, source, first_seen) VALUES (1, 7, 'holiday.png', 'import', 2);
                INSERT INTO known_hashes(algo, hash, status, file_id, first_seen) VALUES ('sha256', randomblob(32), 'in_library', 7, 3);
                """).RunNonQuery();
            if (version >= 2) c.Cmd("UPDATE known_hashes SET status_changed_at = 17").RunNonQuery();
            if (version >= 3) c.Cmd("INSERT INTO quarantined(name, found_at) VALUES ('ab.png', 18)").RunNonQuery();
            c.Cmd("""
                INSERT INTO import_review(id, kind, staged_name, sha256, md5, size, mime, ext, arrival_name, created_at)
                VALUES (5, 'in_trash', 'held.png', randomblob(32), randomblob(16), 8, 'image/png', 'png', 'held.png', 19);
                INSERT INTO jobs(id, type, payload, state, created_at, updated_at) VALUES (6, 'import', '{}', 'queued', 20, 21);
                """).RunNonQuery();
            if (version >= 4)
                c.Cmd("""
                    INSERT INTO tags(id, group_id, name, display, created_at) VALUES (8, 1, 'sky', 'sky', 22);
                    INSERT INTO file_tags(tag_id, file_id, origin_id, added_at) VALUES (8, 7, 1, 23);
                    UPDATE files SET rating = 2, tag_count = 1 WHERE id = 7;
                    UPDATE tags SET file_count = 1 WHERE id = 8;
                    """).RunNonQuery();
            before = Dump(c, version);
        }

        await using var s = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(1_700_000_000_000), new FileStore());

        Assert.Equal(7, s.Db.UserVersion);
        using (var c = s.Db.OpenReader())
        {
            Assert.Equal(before, Dump(c, version));
            if (version < 4)
                Assert.Equal(2L, (long)c.Cmd("SELECT count(*) FROM files WHERE rating IS NULL AND tag_count = 0").RunScalar()!);
            Assert.Equal(["5|"], Rows(c, "SELECT id, folder_target FROM import_review"));
            Assert.Equal(0L, (long)c.Cmd("SELECT (SELECT count(*) FROM folders) + (SELECT count(*) FROM folder_files) + (SELECT count(*) FROM export_items) + (SELECT count(*) FROM folder_moves)").RunScalar()!);
        }

        using var backup = Connect(Assert.Single(Directory.GetFiles(s.Layout.BackupFolder)), SqliteOpenMode.ReadOnly);
        backup.Open();
        Assert.Equal((long)version, (long)backup.Cmd("PRAGMA user_version").RunScalar()!);
        Assert.Equal(before, Dump(backup, version));
    }

    [Fact]
    public async Task Built_in_groups_exist()
    {
        using var tmp = new TempDir();
        await using var s = await CreateAsync(tmp);
        using var c = s.Db.OpenReader();
        Assert.Equal(
            ["1||general|blue|0|1", "2|artist|artist|red|1|1", "3|character|character|green|2|1", "4|series|series|purple|3|1", "5|meta|meta|amber|4|1"],
            Rows(c, "SELECT id, name, display, color, position, built_in FROM tag_groups ORDER BY position"));
        Assert.Equal(["1|manual", "2|ai"], Rows(c, "SELECT id, name FROM tag_origins ORDER BY id"));
    }

    [Fact]
    public async Task Trash_and_restore_keep_file_counts()
    {
        using var tmp = new TempDir();
        await using var s = await CreateAsync(tmp);
        var files = SearchSeed.InsertMany(s.Db, 3, (_, _) => { });
        var (sky, sea) = (TagSeed.Tag(s.Db, "sky"), TagSeed.Tag(s.Db, "sea"));
        TagSeed.Give(s.Db, sky, files[0], files[1]);
        TagSeed.Give(s.Db, sea, files[0]);

        await SqlAsync(s.Db, "UPDATE files SET status = 'trashed' WHERE id = $f", files[0]);
        Assert.Equal((1L, 0L), (FileCount(s.Db, sky), FileCount(s.Db, sea)));
        TagSeed.AssertCounts(s.Db);

        await SqlAsync(s.Db, "UPDATE files SET status = 'archived' WHERE id = $f", files[0]);
        Assert.Equal((2L, 1L), (FileCount(s.Db, sky), FileCount(s.Db, sea)));

        // Between inbox and archived nothing moves; neither does writing the same status again.
        await SqlAsync(s.Db, "UPDATE files SET status = 'inbox' WHERE id = $f", files[0]);
        await SqlAsync(s.Db, "UPDATE files SET status = 'archived' WHERE id = $f", files[0]);
        await SqlAsync(s.Db, "UPDATE files SET status = status", files[0]);
        Assert.Equal((2L, 1L), (FileCount(s.Db, sky), FileCount(s.Db, sea)));
        TagSeed.AssertCounts(s.Db);
    }

    [Fact]
    public async Task Deleting_a_live_file_lowers_the_counts()
    {
        using var tmp = new TempDir();
        await using var s = await CreateAsync(tmp);
        var files = SearchSeed.InsertMany(s.Db, 3, (_, _) => { });
        var sky = TagSeed.Tag(s.Db, "sky");
        TagSeed.Give(s.Db, sky, [.. files]);
        await SqlAsync(s.Db, "UPDATE files SET status = 'trashed' WHERE id = $f", files[1]);
        Assert.Equal(2L, FileCount(s.Db, sky));

        await SqlAsync(s.Db, "DELETE FROM files WHERE id = $f", files[1]);   // trashed: already not counted
        Assert.Equal(2L, FileCount(s.Db, sky));
        await SqlAsync(s.Db, "DELETE FROM files WHERE id = $f", files[0]);
        Assert.Equal(1L, FileCount(s.Db, sky));
        TagSeed.AssertCounts(s.Db);
    }

    [Fact]
    public async Task Two_origins_count_once()
    {
        using var tmp = new TempDir();
        await using var s = await CreateAsync(tmp);
        var files = SearchSeed.InsertMany(s.Db, 2, (_, _) => { });
        var sky = TagSeed.Tag(s.Db, "sky");
        TagSeed.Give(s.Db, sky, files[0], files[1]);
        await SqlAsync(s.Db, "INSERT INTO file_tags(tag_id, file_id, origin_id, added_at) SELECT id, $f, 2, 0 FROM tags", files[0]);
        TagSeed.Give(s.Db, sky, files[0]);
        TagSeed.AssertCounts(s.Db);

        await SqlAsync(s.Db, "UPDATE files SET status = 'trashed' WHERE id = $f", files[0]);
        Assert.Equal(1L, FileCount(s.Db, sky));
        await SqlAsync(s.Db, "UPDATE files SET status = 'inbox' WHERE id = $f", files[0]);
        Assert.Equal(2L, FileCount(s.Db, sky));
        await SqlAsync(s.Db, "DELETE FROM files WHERE id = $f", files[0]);
        Assert.Equal(1L, FileCount(s.Db, sky));
        TagSeed.AssertCounts(s.Db);
    }

    [Fact]
    public async Task Trigram_index_follows_inserts_renames_and_deletes()
    {
        using var tmp = new TempDir();
        await using var s = await CreateAsync(tmp);
        var tag = TagSeed.Tag(s.Db, "blue_eyes");
        Assert.Equal([tag], Find(s.Db, "ue_ey"));

        await SqlAsync(s.Db, "UPDATE tags SET name = 'red_hair' WHERE id = $f", tag);
        Assert.Empty(Find(s.Db, "ue_ey"));
        Assert.Equal([tag], Find(s.Db, "d_hai"));
        await SqlAsync(s.Db, "INSERT INTO tags_fts(tags_fts, rank) VALUES ('integrity-check', 1)", 0);

        await SqlAsync(s.Db, "DELETE FROM tags WHERE id = $f", tag);
        Assert.Empty(Find(s.Db, "d_hai"));
        await SqlAsync(s.Db, "INSERT INTO tags_fts(tags_fts, rank) VALUES ('integrity-check', 1)", 0);
    }

    [Fact]
    public async Task A_backup_keeps_the_trigram_index()
    {
        using var tmp = new TempDir();
        var clock = new FakeClock(1_700_000_000_000);
        var files = new FileStore();
        long tag;
        string backup;
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, clock, files))
        {
            tag = TagSeed.Tag(s.Db, "blue_eyes");
            TagSeed.Give(s.Db, tag, SearchSeed.Insert(s.Db));
            backup = await s.Backups.CreateAsync("test");
            await SqlAsync(s.Db, "DELETE FROM tags WHERE id = $f", tag);
        }

        clock.NowMs += 60_000;
        Assert.Equal(Path.GetFileName(backup), await LibraryRestore.RestoreNewestAsync(tmp.Path, files, clock));
        await using var restored = await LibrarySession.OpenAsync(tmp.Path, clock, files);

        Assert.Equal([tag], Find(restored.Db, "ue_ey"));
        TagSeed.AssertCounts(restored.Db);
        await SqlAsync(restored.Db, "INSERT INTO tags_fts(tags_fts, rank) VALUES ('integrity-check', 1)", 0);
    }

    [Fact]
    public async Task Rating_and_colour_constraints()
    {
        using var tmp = new TempDir();
        await using var s = await CreateAsync(tmp);
        var file = SearchSeed.Insert(s.Db);
        foreach (var rating in new[] { 0, 3 })
            await SqlAsync(s.Db, $"UPDATE files SET rating = {rating} WHERE id = $f", file);
        foreach (var rating in new[] { -1, 4 })
        {
            var e = await Assert.ThrowsAsync<SqliteException>(() => SqlAsync(s.Db, $"UPDATE files SET rating = {rating} WHERE id = $f", file));
            Assert.Contains("CHECK constraint failed", e.Message, StringComparison.Ordinal);
        }

        var colour = await Assert.ThrowsAsync<SqliteException>(() => SqlAsync(s.Db,
            "INSERT INTO tag_groups(name, display, color, position) VALUES ('x', 'x', NULL, $f)", 9));
        Assert.Contains("NOT NULL constraint failed: tag_groups.color", colour.Message, StringComparison.Ordinal);

        var tag = TagSeed.Tag(s.Db, "sky");
        Assert.Contains("UNIQUE", Assert.Throws<SqliteException>(() => TagSeed.Tag(s.Db, "sky")).Message, StringComparison.Ordinal);
        TagSeed.Tag(s.Db, "sky", "artist");   // the same name in another group is another tag
        Assert.Throws<SqliteException>(() => TagSeed.Synonym(s.Db, tag, tag));
        Assert.Throws<SqliteException>(() => TagSeed.Parent(s.Db, tag, tag));
    }

    private static Task<LibrarySession> CreateAsync(TempDir tmp) =>
        LibrarySession.CreateAsync(tmp.Path, new FakeClock(1_700_000_000_000), new FileStore());

    private static Task SqlAsync(SqliteDatabase db, string sql, long f) => db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.Cmd(sql, tx).P("$f", f);
        return cmd.ExecuteNonQuery();
    });

    private static long FileCount(SqliteDatabase db, long tag)
    {
        using var c = db.OpenReader();
        using var cmd = c.Cmd("SELECT file_count FROM tags WHERE id = $t").P("$t", tag);
        return (long)cmd.ExecuteScalar()!;
    }

    private static List<long> Find(SqliteDatabase db, string part)
    {
        using var c = db.OpenReader();
        using var cmd = c.Cmd("SELECT rowid FROM tags_fts WHERE tags_fts MATCH $q").P("$q", "\"" + part + "\"");
        using var r = cmd.ExecuteReader();
        var ids = new List<long>();
        while (r.Read()) ids.Add(r.GetInt64(0));
        return ids;
    }

    /// <summary>Every row of the tables a library of <paramref name="version"/> already has, in the columns it has there.</summary>
    private static List<string> Dump(SqliteConnection c, int version) =>
    [
        .. Rows(c, "SELECT id, hex(sha256), storage, ext, hex(md5), size, mime, width, height, status, restore_status, trashed_at, decode_state, imported_at, modified_at, disk_mtime FROM files ORDER BY id"),
        .. Rows(c, "SELECT id, file_id, name, source, first_seen FROM file_names ORDER BY id"),
        .. Rows(c, "SELECT algo, hex(hash), status, file_id, first_seen FROM known_hashes ORDER BY algo, hash"),
        .. version >= 2 ? Rows(c, "SELECT algo, hex(hash), status_changed_at FROM known_hashes ORDER BY algo, hash") : [],
        .. version >= 3 ? Rows(c, "SELECT name, found_at FROM quarantined ORDER BY name") : [],
        .. Rows(c, "SELECT id, kind, staged_name, hex(sha256), hex(md5), size, mime, ext, arrival_name, created_at FROM import_review ORDER BY id"),
        .. Rows(c, "SELECT id, type, payload, state, created_at, updated_at FROM jobs ORDER BY id"),
        .. version >= 4 ? Rows(c, "SELECT id, group_id, name, display, file_count, created_at FROM tags ORDER BY id") : [],
        .. version >= 4 ? Rows(c, "SELECT tag_id, file_id, origin_id, added_at FROM file_tags ORDER BY tag_id") : [],
        .. version >= 4 ? Rows(c, "SELECT id, rating, tag_count FROM files ORDER BY id") : [],
    ];

    private static List<string> Rows(SqliteConnection c, string sql)
    {
        using var cmd = c.Cmd(sql);
        using var r = cmd.ExecuteReader();
        var rows = new List<string>();
        while (r.Read())
            rows.Add(string.Join('|', Enumerable.Range(0, r.FieldCount).Select(i => Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture))));
        return rows;
    }

    private static SqliteConnection Connect(string path, SqliteOpenMode mode = SqliteOpenMode.ReadWriteCreate) =>
        new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, Mode = mode }.ToString());
}
