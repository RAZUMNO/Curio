using System.Globalization;
using System.Text.RegularExpressions;
using Curio.Core.Search;
using Curio.Data.Library;
using Curio.Data.Migrations;
using Curio.Data.Search;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Curio.Media.Files;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Tests;

/// <summary>
/// The library database's one starting script, against <c>fixtures/library/version-7.db</c>: a library made by the seven
/// steps it replaces, before they were deleted.
/// </summary>
public class StartSchemaTests
{
    private const string Prefix = LibrarySession.LibraryMigrations;

    private static string Fixture => Path.Combine(AppContext.BaseDirectory, "fixtures", "library", "version-7.db");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void The_first_script_is_seven_and_there_is_one()
    {
        var scripts = typeof(Migrator).Assembly.GetManifestResourceNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal));

        Assert.Equal(Prefix + "0007_start.sql", Assert.Single(scripts));
        Assert.Equal(7, Migrator.Oldest(Prefix));
        Assert.Equal(7, Migrator.Newest(Prefix));
        Assert.Equal(1, Migrator.Oldest("Curio.Data.Migrations.Thumbs."));   // never too old: there is nothing below 1
    }

    [Fact]
    public void A_new_library_has_the_tables_of_the_old_steps()
    {
        using var tmp = new TempDir();
        File.Copy(Fixture, tmp.File("old.db"));
        using var old = Connect(tmp.File("old.db"));
        using var made = Connect(tmp.File("new.db"));
        Assert.Equal(7, Migrator.Migrate(made, Prefix, null));

        Assert.Equal(Describe(old), Describe(made));
    }

    [Fact]
    public async Task A_library_of_today_opens_unchanged()
    {
        using var tmp = new TempDir();
        File.Copy(Fixture, tmp.File("library.db"));
        List<string> before;
        using (var c = Connect(tmp.File("library.db"))) before = Content(c);
        var updating = false;

        await using var s = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(1_700_000_000_000), new FileStore(), () => updating = true);

        Assert.False(updating);
        Assert.False(Directory.Exists(s.Layout.BackupFolder) && Directory.GetFiles(s.Layout.BackupFolder).Length > 0);
        Assert.Equal(7, s.Db.UserVersion);
        using (var c = s.Db.OpenReader()) Assert.Equal(before, Content(c));

        var index = new TagIndex(s.Db);
        await using var tags = await TagService.OpenAsync(s.Db, index, new FakeClock(0));   // reads the rules
        var engine = new SearchEngine(s.Db, index);
        async Task<long[]> Find(string query) =>
            [.. (await SearchTestKit.Collect(engine, new SearchRequest(SearchTestKit.Parse(query), LibraryView.All, SortOrder.Default), Ct)).Order()];
        Assert.Equal(new long[] { 1, 2 }, await Find("sky"));       // blue_sky is a child of sky
        Assert.Equal(new long[] { 1, 2 }, await Find("heaven"));    // a synonym of it
        Assert.Equal(new long[] { 2 }, await Find("name:sunset"));
        await using var folders = await Folders.FolderService.OpenAsync(s.Db, new TagIndex(s.Db), new FakeClock(0));
        Assert.Equal(["Fate"], folders.Tree.Children(null).Select(f => f.Name));
        Assert.Equal(["Saber"], folders.Tree.Children(folders.Tree.Children(null)[0].Id).Select(f => f.Name));
        Assert.Equal(["Blue"], folders.Smart.Select(f => f.Name));
    }

    private static SqliteConnection Connect(string path)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        c.Open();
        return c;
    }

    // Everything SQLite knows about the schema, and the rows every library starts with.
    private static List<string> Describe(SqliteConnection c)
    {
        var lines = Rows(c, "SELECT type, name, tbl_name, sql FROM sqlite_master ORDER BY type, name").Select(Normalize).ToList();
        lines.AddRange(Rows(c, "SELECT name, type, ncol, wr, strict FROM pragma_table_list WHERE schema = 'main' ORDER BY name"));
        foreach (var table in Rows(c, "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name"))
        {
            lines.Add("table " + table);
            lines.AddRange(Rows(c, $"SELECT * FROM pragma_table_xinfo('{table}')"));
            // In SQLite's own order, the newest first: its planner breaks a tie between two indexes by it.
            lines.AddRange(Rows(c, $"SELECT name, \"unique\", origin, partial FROM pragma_index_list('{table}')"));
            lines.AddRange(Rows(c, $"SELECT * FROM pragma_foreign_key_list('{table}')"));
        }

        foreach (var index in Rows(c, "SELECT name FROM sqlite_master WHERE type = 'index' ORDER BY name"))
        {
            lines.Add("index " + index);
            lines.AddRange(Rows(c, $"SELECT * FROM pragma_index_xinfo('{index}')"));
        }

        lines.AddRange(Rows(c, "SELECT * FROM tag_groups ORDER BY id"));
        lines.AddRange(Rows(c, "SELECT * FROM tag_origins ORDER BY id"));
        lines.Add("version " + Assert.Single(Rows(c, "PRAGMA user_version")));
        return lines;
    }

    // Comments, white space and the quotes ALTER TABLE … RENAME leaves do not count.
    private static string Normalize(string sql)
    {
        sql = Regex.Replace(sql, "--[^\n]*", "").Replace("\"", "", StringComparison.Ordinal);
        sql = Regex.Replace(sql, @"\s+", " ");
        return Regex.Replace(sql, @" ?([(),]) ?", "$1");
    }

    private static List<string> Content(SqliteConnection c) =>
    [
        .. new[] { "files", "file_names", "tags", "file_tags", "tag_aliases", "tag_parents", "folders", "folder_files", "findings", "import_review" }
            .SelectMany(t => Rows(c, $"SELECT * FROM {t}")),
    ];

    private static List<string> Rows(SqliteConnection c, string sql)
    {
        using var cmd = c.Cmd(sql);
        using var r = cmd.ExecuteReader();
        var rows = new List<string>();
        while (r.Read())
        {
            rows.Add(string.Join('|', Enumerable.Range(0, r.FieldCount).Select(i =>
                r.IsDBNull(i) ? "-" : r.GetValue(i) is byte[] b ? Convert.ToHexString(b) : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture))));
        }

        return rows;
    }
}
