using System.Globalization;
using Microsoft.Data.Sqlite;
using Curio.Data.Library;
using Curio.Data.Sql;
using Curio.Media.Files;

namespace Curio.Data.Tests;

/// <summary>Migration 0005: folders, smart folders, the held file's target and the export rows.</summary>
public class FolderSchemaTests
{
    [Fact]
    public async Task Tables_and_indexes_are_as_specified()
    {
        using var tmp = new TempDir();
        await using var s = await CreateAsync(tmp);
        using var c = s.Db.OpenReader();

        Assert.Equal(
            ["id INTEGER 0 1", "kind TEXT 1 0", "parent_id INTEGER 0 0", "name TEXT 1 0", "name_key TEXT 1 0", "position INTEGER 1 0",
             "query TEXT 0 0", "view TEXT 0 0", "sort_key TEXT 0 0", "descending INTEGER 0 0", "created_at INTEGER 1 0"],
            Columns(c, "folders"));
        Assert.Equal(["folder_id INTEGER 1 1", "file_id INTEGER 1 2", "position INTEGER 1 0", "added_at INTEGER 1 0"], Columns(c, "folder_files"));
        Assert.Equal(
            ["job_id INTEGER 1 1", "seq INTEGER 1 2", "file_id INTEGER 1 0", "rel_path TEXT 1 0", "done TEXT 0 0", "text_file TEXT 0 0", "detail TEXT 0 0"],
            Columns(c, "export_items"));
        Assert.Contains("folder_target TEXT 0 0", Columns(c, "import_review"));

        Assert.Equal(
            ["export_items 1 1", "folder_files 1 1", "folders 1 0"],
            Rows(c, "SELECT name, strict, wr FROM pragma_table_list WHERE name IN ('folders', 'folder_files', 'export_items') ORDER BY name"));
        Assert.Equal(
            ["CREATE INDEX ix_folder_files_file ON folder_files(file_id)",
             "CREATE INDEX ix_folder_files_order ON folder_files(folder_id, position, file_id)",
             "CREATE INDEX ix_folders_parent ON folders(parent_id)",
             "CREATE UNIQUE INDEX ux_folders_sibling ON folders(kind, ifnull(parent_id, 0), name_key)"],
            Rows(c, "SELECT sql FROM sqlite_master WHERE type = 'index' AND tbl_name IN ('folders', 'folder_files', 'export_items') AND sql IS NOT NULL ORDER BY name")
                .Select(sql => string.Join(' ', sql.Split(' ', StringSplitOptions.RemoveEmptyEntries))));
    }

    [Fact]
    public async Task Sibling_names_are_unique_per_kind_and_parent()
    {
        using var tmp = new TempDir();
        await using var s = await CreateAsync(tmp);
        var top = FolderSeed.Folder(s.Db, "Fate");
        var other = FolderSeed.Folder(s.Db, "Other");
        FolderSeed.Folder(s.Db, "Saber", top);
        FolderSeed.Smart(s.Db, "Blue", "sky");

        AssertRefused("UNIQUE", () => FolderSeed.Folder(s.Db, "fate"));
        AssertRefused("UNIQUE", () => FolderSeed.Folder(s.Db, "SABER", top));
        AssertRefused("UNIQUE", () => FolderSeed.Smart(s.Db, "BLUE", "sea"));

        FolderSeed.Folder(s.Db, "Saber", other);   // another parent
        FolderSeed.Folder(s.Db, "Saber");          // the top
        FolderSeed.Smart(s.Db, "Fate", "sky");     // a smart folder beside a folder
        FolderSeed.Folder(s.Db, "Blue");           // and the other way round
    }

    [Theory]
    [InlineData("'smart', NULL, NULL, NULL", "CHECK")]        // a smart folder without a query
    [InlineData("'manual', NULL, 'sky', NULL", "CHECK")]      // a folder with one
    [InlineData("'smart', 1, 'sky', NULL", "CHECK")]          // a smart folder below a folder
    [InlineData("'other', NULL, NULL, NULL", "CHECK")]
    [InlineData("'smart', NULL, 'sky', 2", "CHECK")]          // descending is 0 or 1
    [InlineData("'manual', 999, NULL, NULL", "FOREIGN KEY")]
    public async Task Kind_and_query_belong_together(string values, string refusal)
    {
        using var tmp = new TempDir();
        await using var s = await CreateAsync(tmp);
        Assert.Equal(1L, FolderSeed.Folder(s.Db, "Fate"));

        AssertRefused(refusal, () => Sql(s.Db,
            $"INSERT INTO folders(kind, parent_id, query, descending, name, name_key, position, created_at) VALUES ({values}, 'x', 'x', 0, 0)"));
    }

    [Fact]
    public async Task Deleting_a_folder_takes_its_subtree_and_no_file()
    {
        using var tmp = new TempDir();
        await using var s = await CreateAsync(tmp);
        var files = SearchSeed.InsertMany(s.Db, 3, (_, _) => { });
        var top = FolderSeed.Folder(s.Db, "a");
        var child = FolderSeed.Folder(s.Db, "b", top);
        var grandchild = FolderSeed.Folder(s.Db, "c", child);
        var kept = FolderSeed.Folder(s.Db, "d");
        FolderSeed.Put(s.Db, top, files[0]);
        FolderSeed.Put(s.Db, grandchild, files[1], files[2]);
        FolderSeed.Put(s.Db, kept, files[0]);

        Sql(s.Db, $"DELETE FROM folders WHERE id = {top}");

        using var c = s.Db.OpenReader();
        Assert.Equal([$"{kept}"], Rows(c, "SELECT id FROM folders"));
        Assert.Equal([$"{kept} {files[0]}"], Rows(c, "SELECT folder_id, file_id FROM folder_files"));
        Assert.Equal(3L, (long)c.Cmd("SELECT count(*) FROM files").RunScalar()!);
    }

    [Fact]
    public async Task Deleting_a_file_or_job_takes_its_rows()
    {
        using var tmp = new TempDir();
        await using var s = await CreateAsync(tmp);
        var files = SearchSeed.InsertMany(s.Db, 2, (_, _) => { });
        var folder = FolderSeed.Folder(s.Db, "a");
        FolderSeed.Put(s.Db, folder, files[0], files[1]);
        Sql(s.Db, $"""
            INSERT INTO jobs(id, type, payload, state, created_at, updated_at) VALUES (1, 'export', '', 'queued', 0, 0), (2, 'export', '', 'queued', 0, 0);
            INSERT INTO export_items(job_id, seq, file_id, rel_path) VALUES (1, 0, {files[0]}, 'a.png'), (1, 1, {files[1]}, 'b.png'), (2, 0, {files[0]}, 'a.png')
            """);

        Sql(s.Db, $"DELETE FROM files WHERE id = {files[0]}");
        using (var c = s.Db.OpenReader())
        {
            Assert.Equal([$"{folder} {files[1]}"], Rows(c, "SELECT folder_id, file_id FROM folder_files"));
            // An export row has no reference to its file: a purged file is reported, not dropped.
            Assert.Equal(3L, (long)c.Cmd("SELECT count(*) FROM export_items").RunScalar()!);
        }

        Sql(s.Db, "DELETE FROM jobs WHERE id = 1");
        using (var c = s.Db.OpenReader())
            Assert.Equal(["2 0"], Rows(c, "SELECT job_id, seq FROM export_items"));
    }

    private static Task<LibrarySession> CreateAsync(TempDir tmp) =>
        LibrarySession.CreateAsync(tmp.Path, new FakeClock(1_700_000_000_000), new FileStore());

    private static void AssertRefused(string constraint, Action write) =>
        Assert.Contains(constraint + " constraint failed", Assert.Throws<SqliteException>(write).Message, StringComparison.Ordinal);

    private static void Sql(SqliteDatabase db, string sql) => db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.Cmd(sql, tx);
        return cmd.ExecuteNonQuery();
    }).GetAwaiter().GetResult();

    /// <summary>Name, type, not-null and place in the primary key of every column.</summary>
    private static List<string> Columns(SqliteConnection c, string table) =>
        Rows(c, $"SELECT name, type, \"notnull\", pk FROM pragma_table_info('{table}') ORDER BY cid");

    private static List<string> Rows(SqliteConnection c, string sql)
    {
        using var cmd = c.Cmd(sql);
        using var r = cmd.ExecuteReader();
        var rows = new List<string>();
        while (r.Read())
            rows.Add(string.Join(' ', Enumerable.Range(0, r.FieldCount).Select(i => Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture))));
        return rows;
    }
}
