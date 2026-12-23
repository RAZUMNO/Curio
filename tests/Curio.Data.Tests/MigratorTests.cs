using Microsoft.Data.Sqlite;
using Curio.Data.Migrations;
using Curio.Data.Sql;

namespace Curio.Data.Tests;

public class MigratorTests
{
    private const string Prefix = "Curio.Data.Migrations.Library.";

    [Fact]
    public void Empty_db_gets_all_tables_and_the_latest_version()
    {
        using var tmp = new TempDir();
        var called = false;
        using (var c = Connect(tmp, "library.db"))
        {
            c.Open();
            Assert.Equal(7, Migrator.Migrate(c, Prefix, () => called = true));
            Assert.False(called);   // empty DB: no backup needed
            var tables = new List<string>();
            using (var cmd = c.Cmd("SELECT name FROM sqlite_master WHERE type IN ('table','trigger') ORDER BY name"))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read()) tables.Add(r.GetString(0));
            }

            foreach (var t in new[] { "files", "file_names", "file_names_fts", "known_hashes", "import_review", "jobs", "settings", "findings", "quarantined", "folders", "folder_files", "folder_moves", "export_items", "file_names_ai", "file_names_ad" })
                Assert.Contains(t, tables);
            Assert.Equal(7, Migrator.Migrate(c, Prefix, () => called = true));   // no-op
            Assert.False(called);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Upgrading_from_version_6_fills_the_sort_keys_or_changes_nothing(bool failing)
    {
        using var tmp = new TempDir();
        using var c = Connect(tmp, "library.db");
        c.Open();
        foreach (var script in typeof(Migrator).Assembly.GetManifestResourceNames()
                     .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal).Take(6))
        {
            using var reader = new StreamReader(typeof(Migrator).Assembly.GetManifestResourceStream(script)!);
            c.Cmd(reader.ReadToEnd()).RunNonQuery();
        }

        c.Cmd("""
            PRAGMA user_version = 6;
            INSERT INTO tags(group_id, name, display, file_count, created_at)
            VALUES (1, 'zz20', 'ZZ20', 1, 0), (1, 'zz3', 'zz3', 1, 0), (2, 'wlop', 'WLOP', 0, 0), (1, 'page_007', 'page_007', 0, 0)
            """).RunNonQuery();
        // Stands in for a crash in the middle of the fill.
        if (failing) c.Cmd("CREATE TRIGGER stop BEFORE UPDATE ON tags WHEN old.name = 'wlop' BEGIN SELECT RAISE(ABORT, 'stop'); END").RunNonQuery();

        if (failing)
        {
            Assert.ThrowsAny<SqliteException>(() => Migrator.Migrate(c, Prefix, null));
            Assert.Equal(6L, (long)c.Cmd("PRAGMA user_version").RunScalar()!);
            Assert.Equal(0L, (long)c.Cmd("SELECT count(*) FROM pragma_table_info('tags') WHERE name = 'sort_key'").RunScalar()!);
            Assert.Equal(1L, (long)c.Cmd("SELECT count(*) FROM sqlite_master WHERE name = 'ix_tags_count' AND sql LIKE '%file_count DESC, name)%'").RunScalar()!);
            return;
        }

        Assert.Equal(7, Migrator.Migrate(c, Prefix, null));

        var keys = new List<string>();
        using (var cmd = c.Cmd("SELECT name || ' ' || sort_key FROM tags ORDER BY sort_key, name"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read()) keys.Add(r.GetString(0));
        }

        Assert.Equal(["page_007 page_017", "wlop wlop", "zz3 zz013", "zz20 zz0220"], keys);
        Assert.Equal(2L, (long)c.Cmd("SELECT count(*) FROM sqlite_master WHERE type = 'index' AND name IN ('ix_tags_sort', 'ix_tags_count') AND sql LIKE '%sort_key, name)%'").RunScalar()!);
        // The names did not change, so the trigram index did not have to.
        c.Cmd("INSERT INTO tags_fts(tags_fts) VALUES('integrity-check')").RunNonQuery();
    }

    [Fact]
    public void The_Tags_page_and_the_suggestions_read_in_the_order_of_their_indexes()
    {
        using var tmp = new TempDir();
        using var c = Connect(tmp, "library.db");
        c.Open();
        Migrator.Migrate(c, Prefix, null);

        Assert.Equal(["SCAN t USING COVERING INDEX ix_tags_sort"], QueryPlan(c, "SELECT t.id FROM tags t ORDER BY t.sort_key, t.name, t.id"));
        Assert.Equal(["SCAN t USING COVERING INDEX ix_tags_sort"], QueryPlan(c, "SELECT t.id FROM tags t ORDER BY t.sort_key DESC, t.name DESC, t.id DESC"));
        Assert.Equal(["SEARCH t USING COVERING INDEX ix_tags_group_sort (group_id=?)"],
            QueryPlan(c, "SELECT t.id FROM tags t WHERE t.group_id = $g ORDER BY t.sort_key, t.name, t.id"));
        var walk = QueryPlan(c, """
            SELECT t.id, g.name FROM tags t INDEXED BY ix_tags_count CROSS JOIN tag_groups g ON g.id = t.group_id
             WHERE t.name > $p AND t.name < $q AND t.file_count > 0
             ORDER BY t.file_count DESC, t.sort_key, t.name, g.position LIMIT 10
            """);
        Assert.Equal("SEARCH t USING INDEX ix_tags_count (file_count>?)", walk[0]);
        // Only the groups' own order, between equal names, is left to sort.
        Assert.DoesNotContain("USE TEMP B-TREE FOR ORDER BY", walk);
    }

    [Fact]
    public void Deleting_a_file_row_reaches_its_findings_and_review_matches_through_indexes()
    {
        using var tmp = new TempDir();
        using var c = Connect(tmp, "library.db");
        c.Open();
        Migrator.Migrate(c, Prefix, null);

        // A purge deletes files rows: their findings go (ON DELETE CASCADE) and held near matches lose their match
        // (ON DELETE SET NULL). Without indexes on the child columns, each deleted row scans both tables.
        var delete = QueryPlan(c, "DELETE FROM files WHERE id=$id");
        Assert.DoesNotContain(delete, d => d.StartsWith("SCAN findings", StringComparison.Ordinal));
        Assert.DoesNotContain(delete, d => d.StartsWith("SCAN import_review", StringComparison.Ordinal));
        Assert.Equal(["SEARCH import_review USING INDEX ix_import_review_match (match_file_id=?)"],
            QueryPlan(c, "UPDATE import_review SET match_hash=$sha WHERE match_file_id=$id"));
        Assert.Matches(@"^SEARCH findings USING (COVERING )?INDEX ix_findings_file \(file_id=\?\)$", Assert.Single(QueryPlan(c, "DELETE FROM findings WHERE file_id=$f")));
    }

    [Fact]
    public void Newer_db_is_refused()
    {
        using var tmp = new TempDir();
        using var c = Connect(tmp, "x.db");
        c.Open();
        c.Cmd("PRAGMA user_version = 99").RunNonQuery();
        var e = Assert.Throws<DatabaseTooNewException>(() => Migrator.Migrate(c, Prefix, null));
        Assert.Equal(99, e.DatabaseVersion);
    }

    [Fact]
    public void Before_first_migration_runs_only_for_a_non_empty_db_with_pending_migrations()
    {
        using var tmp = new TempDir();
        using var c = Connect(tmp, "old.db");
        c.Open();
        c.Cmd("CREATE TABLE legacy(x INTEGER)").RunNonQuery();
        var calls = 0;
        Assert.Equal(7, Migrator.Migrate(c, Prefix, () => calls++));
        Assert.Equal(1, calls);
        Assert.Equal(7, Migrator.Migrate(c, Prefix, () => calls++));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void File_names_fts_follows_inserts_and_deletes()
    {
        using var tmp = new TempDir();
        using var c = Connect(tmp, "fts.db");
        c.Open();
        Migrator.Migrate(c, Prefix, null);
        c.Cmd("INSERT INTO files(id, sha256, ext, md5, size, mime, imported_at, modified_at, disk_mtime) VALUES (1, zeroblob(32), 'png', zeroblob(16), 1, 'image/png', 0, 0, 0)").RunNonQuery();
        c.Cmd("INSERT INTO file_names(id, file_id, name, source, first_seen) VALUES (1, 1, 'holiday photo.png', 'import', 0)").RunNonQuery();
        Assert.Equal(1L, (long)c.Cmd("SELECT count(*) FROM file_names_fts WHERE file_names_fts MATCH 'liday'").RunScalar()!);
        c.Cmd("DELETE FROM file_names WHERE id = 1").RunNonQuery();
        Assert.Equal(0L, (long)c.Cmd("SELECT count(*) FROM file_names_fts WHERE file_names_fts MATCH 'liday'").RunScalar()!);
    }

    [Fact]
    public void File_names_fts_follows_updates()
    {
        using var tmp = new TempDir();
        using var c = Connect(tmp, "fts-u.db");
        c.Open();
        Migrator.Migrate(c, Prefix, null);
        c.Cmd("INSERT INTO files(id, sha256, ext, md5, size, mime, imported_at, modified_at, disk_mtime) VALUES (1, zeroblob(32), 'png', zeroblob(16), 1, 'image/png', 0, 0, 0)").RunNonQuery();
        c.Cmd("INSERT INTO file_names(id, file_id, name, source, first_seen) VALUES (1, 1, 'holiday photo.png', 'import', 0)").RunNonQuery();
        c.Cmd("UPDATE file_names SET name = 'sunset beach.png' WHERE id = 1").RunNonQuery();
        c.Cmd("INSERT INTO file_names_fts(file_names_fts) VALUES('integrity-check')").RunNonQuery();
        Assert.Equal(1L, (long)c.Cmd("SELECT count(*) FROM file_names_fts WHERE file_names_fts MATCH 'sunset'").RunScalar()!);
        Assert.Equal(0L, (long)c.Cmd("SELECT count(*) FROM file_names_fts WHERE file_names_fts MATCH 'liday'").RunScalar()!);
    }

    [Fact]
    public void Failing_migration_leaves_version_and_schema_untouched()
    {
        using var tmp = new TempDir();
        using var c = Connect(tmp, "fail.db");
        c.Open();
        Assert.ThrowsAny<SqliteException>(() => Migrator.Migrate(c, typeof(MigratorTests).Assembly, "Curio.Data.Tests.TestMigrations.Failing.", null));
        Assert.Equal(0L, (long)c.Cmd("PRAGMA user_version").RunScalar()!);
        Assert.Equal(0L, (long)c.Cmd("SELECT count(*) FROM sqlite_master WHERE name = 'partial_a'").RunScalar()!);
    }

    [Fact]
    public void Duplicate_version_numbers_are_rejected()
    {
        using var tmp = new TempDir();
        using var c = Connect(tmp, "dup.db");
        c.Open();
        Assert.Throws<InvalidOperationException>(() => Migrator.Migrate(c, typeof(MigratorTests).Assembly, "Curio.Data.Tests.TestMigrations.Duplicate.", null));
        Assert.Equal(0L, (long)c.Cmd("SELECT count(*) FROM sqlite_master WHERE type = 'table'").RunScalar()!);
    }

    [Fact]
    public async Task Migrates_m1a_library_to_the_latest_version()
    {
        using var tmp = new TempDir();
        // An M1a library: only 0001 applied (user_version 1), with a file and a remembered deletion in it.
        using (var c = Connect(tmp, "library.db"))
        {
            c.Open();
            using (var stream = typeof(Migrator).Assembly.GetManifestResourceStream(Prefix + "0001_initial.sql")!)
            using (var reader = new StreamReader(stream))
                c.Cmd(reader.ReadToEnd()).RunNonQuery();
            c.Cmd("PRAGMA user_version = 1").RunNonQuery();
            c.Cmd("INSERT INTO files(id, sha256, ext, md5, size, mime, imported_at, modified_at, disk_mtime) VALUES (7, zeroblob(32), 'png', zeroblob(16), 5, 'image/png', 11, 11, 11)").RunNonQuery();
            c.Cmd("INSERT INTO known_hashes(algo, hash, status, file_id, first_seen) VALUES ('sha256', zeroblob(32), 'deleted', NULL, 3)").RunNonQuery();
        }

        await using var s = await Curio.Data.Library.LibrarySession.OpenAsync(tmp.Path, new FakeClock(1_700_000_000_000), new Curio.Media.Files.FileStore());

        Assert.Equal(7, s.Db.UserVersion);
        using (var c = s.Db.OpenReader())
        {
            Assert.Equal(7L, (long)c.Cmd("SELECT id FROM files").RunScalar()!);
            Assert.Equal(DBNull.Value, c.Cmd("SELECT status_changed_at FROM known_hashes WHERE status = 'deleted'").RunScalar());   // written before 0002: unknown
            Assert.Equal(3L, (long)c.Cmd("SELECT first_seen FROM known_hashes").RunScalar()!);
            var indexes = new List<string>();
            using (var cmd = c.Cmd("SELECT name FROM sqlite_master WHERE type = 'index' AND name LIKE 'ix_files_%' ORDER BY name"))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read()) indexes.Add(r.GetString(0));
            }

            foreach (var name in new[] { "ix_files_status_size", "ix_files_status_res", "ix_files_status_duration", "ix_files_live_imported", "ix_files_live_size", "ix_files_live_res", "ix_files_live_duration" })
                Assert.Contains(name, indexes);
            // The Jobs panel counts and lists a batch up to ten times a second (JobStore.CountBatchAsync).
            Assert.Equal(["SEARCH jobs USING COVERING INDEX ix_jobs_batch (batch_id=?)"],
                QueryPlan(c, "SELECT count(*), count(*) FILTER (WHERE state IN ('done','failed','cancelled')) FROM jobs WHERE batch_id=$b"));
        }

        // The pre-migration backup was taken, at version 1.
        var backup = Assert.Single(Directory.GetFiles(s.Layout.BackupFolder));
        using var b = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = backup, Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
        b.Open();
        Assert.Equal(1L, (long)b.Cmd("PRAGMA user_version").RunScalar()!);
    }

    // 0004 rebuilds the findings table: what an M1 library had found stays.
    [Fact]
    public async Task Findings_of_a_version_3_library_survive_the_tag_migration()
    {
        using var tmp = new TempDir();
        using (var c = Connect(tmp, "library.db"))
        {
            c.Open();
            foreach (var script in new[] { "0001_initial.sql", "0002_search.sql", "0003_quarantine.sql" })
            {
                using var stream = typeof(Migrator).Assembly.GetManifestResourceStream(Prefix + script)!;
                using var reader = new StreamReader(stream);
                c.Cmd(reader.ReadToEnd()).RunNonQuery();
            }

            c.Cmd("PRAGMA user_version = 3").RunNonQuery();
            c.Cmd("INSERT INTO files(id, sha256, ext, md5, size, mime, imported_at, modified_at, disk_mtime) VALUES (7, zeroblob(32), 'png', zeroblob(16), 5, 'image/png', 11, 11, 11)").RunNonQuery();
            c.Cmd("""
                INSERT INTO findings(id, kind, file_id, path, detail, found_at)
                VALUES (3, 'missing', 7, NULL, 'gone', 21), (5, 'unknown_in_trash', NULL, '/lib/files/.trash/x', NULL, 22)
                """).RunNonQuery();
        }

        await using var s = await Curio.Data.Library.LibrarySession.OpenAsync(tmp.Path, new FakeClock(1_700_000_000_000), new Curio.Media.Files.FileStore());

        Assert.Equal(7, s.Db.UserVersion);
        var rows = new List<string>();
        using (var c = s.Db.OpenReader())
        using (var cmd = c.Cmd("SELECT id, kind, file_id, path, detail, found_at FROM findings ORDER BY id"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read()) rows.Add(string.Join('|', Enumerable.Range(0, 6).Select(i => r.IsDBNull(i) ? "-" : r.GetValue(i).ToString())));
        }

        Assert.Equal(["3|missing|7|-|gone|21", "5|unknown_in_trash|-|/lib/files/.trash/x|-|22"], rows);
    }

    /// <summary>An unpooled connection: closing it lets go of the file, as the folder's teardown checks (<see cref="TempDir"/>).</summary>
    private static SqliteConnection Connect(TempDir tmp, string name) =>
        new(new SqliteConnectionStringBuilder { DataSource = tmp.File(name), Pooling = false }.ToString());

    /// <summary>The detail lines of <c>EXPLAIN QUERY PLAN</c>, every parameter bound to 1.</summary>
    private static List<string> QueryPlan(SqliteConnection c, string sql)
    {
        using var cmd = c.Cmd("EXPLAIN QUERY PLAN " + sql);
        foreach (var p in System.Text.RegularExpressions.Regex.Matches(sql, @"\$\w+").Select(m => m.Value).Distinct()) cmd.P(p, 1);
        using var r = cmd.ExecuteReader();
        var lines = new List<string>();
        while (r.Read()) lines.Add(r.GetString(3));
        return lines;
    }
}
