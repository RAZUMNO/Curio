using System.Globalization;
using Microsoft.Data.Sqlite;
using Curio.Data.Library;
using Curio.Data.Sql;
using Curio.Media.Files;

namespace Curio.Data.Tests;

/// <summary>The tag tables and their triggers.</summary>
public class TagSchemaTests
{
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

    private static List<string> Rows(SqliteConnection c, string sql)
    {
        using var cmd = c.Cmd(sql);
        using var r = cmd.ExecuteReader();
        var rows = new List<string>();
        while (r.Read())
            rows.Add(string.Join('|', Enumerable.Range(0, r.FieldCount).Select(i => Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture))));
        return rows;
    }
}
