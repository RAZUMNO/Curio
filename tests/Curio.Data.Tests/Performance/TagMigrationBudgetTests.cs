using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Curio.Data.Migrations;
using Curio.Data.Sql;

namespace Curio.Data.Tests.Performance;

/// <summary>Migration 0004 on a 500,000-file library of version 3: under 5 s.</summary>
[Collection(SearchBenchmarkCollection.Name)]
[Trait("Category", "Performance")]
public class TagMigrationBudgetTests(ITestOutputHelper output)
{
    private const string Prefix = "Curio.Data.Migrations.Library.";

    [Fact]
    public void Half_a_million_files_migrate_in_under_five_seconds()
    {
        using var tmp = new TempDir();
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = tmp.File("library.db"), Pooling = false }.ToString());
        c.Open();
        c.Cmd("PRAGMA journal_mode=WAL").RunNonQuery();
        foreach (var script in typeof(Migrator).Assembly.GetManifestResourceNames()
                     .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal))
                     .OrderBy(n => n, StringComparer.Ordinal).Take(3))
        {
            using var reader = new StreamReader(typeof(Migrator).Assembly.GetManifestResourceStream(script)!);
            c.Cmd(reader.ReadToEnd()).RunNonQuery();
        }

        c.Cmd("""
            PRAGMA user_version = 3;
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 500000)
            INSERT INTO files(id, sha256, ext, md5, size, mime, imported_at, modified_at, disk_mtime)
            SELECT i, randomblob(32), 'png', randomblob(16), i, 'image/png', i, i, i FROM n
            """).RunNonQuery();

        var sw = Stopwatch.StartNew();
        var version = Migrator.Migrate(c, Prefix, null);
        output.WriteLine($"migration to {version}: {sw.Elapsed.TotalSeconds:F2} s");

        Assert.Equal(7, version);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
    }

    // Reported, no budget: migration 0007 fills a key for every tag from C#.
    [Fact]
    public void A_hundred_thousand_tags_get_their_sort_keys()
    {
        using var tmp = new TempDir();
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = tmp.File("library.db"), Pooling = false }.ToString());
        c.Open();
        c.Cmd("PRAGMA journal_mode=WAL").RunNonQuery();
        foreach (var script in typeof(Migrator).Assembly.GetManifestResourceNames()
                     .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal))
                     .OrderBy(n => n, StringComparer.Ordinal).Take(6))
        {
            using var reader = new StreamReader(typeof(Migrator).Assembly.GetManifestResourceStream(script)!);
            c.Cmd(reader.ReadToEnd()).RunNonQuery();
        }

        c.Cmd("""
            PRAGMA user_version = 6;
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 100000)
            INSERT INTO tags(group_id, name, display, created_at) SELECT 1, 'tag_' || i, 'x', i FROM n
            """).RunNonQuery();

        var sw = Stopwatch.StartNew();
        Migrator.Migrate(c, Prefix, null);
        output.WriteLine($"migration from 6 with 100,000 tags: {sw.Elapsed.TotalSeconds:F2} s");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
    }
}
