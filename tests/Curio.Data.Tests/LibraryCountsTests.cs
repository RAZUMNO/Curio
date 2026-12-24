using Curio.Core.Folders;
using Curio.Core.Search;
using Curio.Data.Folders;
using Curio.Data.Queries;
using Curio.Data.Search;
using Curio.Data.Sql;
using Curio.Data.Tags;

namespace Curio.Data.Tests;

public sealed class LibraryCountsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Places_count_each_status()
    {
        await using var lib = await FolderLib.NewAsync();
        lib.Files(3);
        SearchSeed.InsertMany(lib.Db, 4, (f, _) => f.Status = "archived");
        SearchSeed.InsertMany(lib.Db, 2, (f, _) => f.Status = "trashed");
        TagSeed.Tag(lib.Db, "one");
        TagSeed.Tag(lib.Db, "two");

        Assert.Equal(new PlaceCounts(3, 7, 2, 2), await LibraryCounts.PlacesAsync(lib.Db, Ct));
    }

    [Fact]
    public async Task A_file_in_two_subfolders_counts_once()
    {
        await using var lib = await FolderLib.NewAsync();
        var file = lib.Files(1)[0];
        var top = await lib.Create("top");
        var one = await lib.Create("one", top);
        var two = await lib.Create("two", top);
        foreach (var folder in new[] { one, two }) await lib.Folders.AddFilesAsync(folder, [file], null, Ct);

        var counts = await LibraryCounts.FoldersAsync(lib.Db, lib.Folders.Tree, withSubfolders: true, Ct);

        Assert.Equal(1, counts[top]);
        Assert.Equal(1, counts[one]);
        Assert.Equal(0, (await LibraryCounts.FoldersAsync(lib.Db, lib.Folders.Tree, withSubfolders: false, Ct))[top]);
    }

    [Fact]
    public async Task Trashed_files_count_nowhere_else()
    {
        await using var lib = await FolderLib.NewAsync();
        var kept = lib.Files(1)[0];
        var gone = SearchSeed.Insert(lib.Db, f => f.Status = "trashed");
        var top = await lib.Create("top");
        var sub = await lib.Create("sub", top);
        await lib.Folders.AddFilesAsync(top, [kept], null, Ct);
        await lib.Folders.AddFilesAsync(sub, [gone], null, Ct);

        Assert.Equal(new PlaceCounts(1, 1, 0, 1), await LibraryCounts.PlacesAsync(lib.Db, Ct));
        foreach (var with in new[] { true, false })
        {
            var counts = await LibraryCounts.FoldersAsync(lib.Db, lib.Folders.Tree, with, Ct);
            Assert.Equal(1, counts[top]);
            Assert.Equal(0, counts[sub]);
            var covers = await LibraryCounts.CoversAsync(lib.Db, lib.Folders.Tree, [top, sub], with, Ct);
            Assert.Equal(kept, covers[top]);
            Assert.False(covers.ContainsKey(sub));
        }
    }

    [Fact]
    public async Task The_cover_is_the_newest_file()
    {
        await using var lib = await FolderLib.NewAsync();
        var newest = SearchSeed.Insert(lib.Db, f => f.ImportedAt = 9_000);   // the lowest id: the time decides, not the id
        var older = SearchSeed.Insert(lib.Db, f => f.ImportedAt = 1_000);
        var tied = SearchSeed.Insert(lib.Db, f => f.ImportedAt = 1_000);
        var top = await lib.Create("top");
        var sub = await lib.Create("sub", top);
        await lib.Folders.AddFilesAsync(top, [older, tied], null, Ct);
        await lib.Folders.AddFilesAsync(sub, [newest], null, Ct);

        Assert.Equal(newest, (await LibraryCounts.CoversAsync(lib.Db, lib.Folders.Tree, [top], true, Ct))[top]);
        Assert.Equal(tied, (await LibraryCounts.CoversAsync(lib.Db, lib.Folders.Tree, [top], false, Ct))[top]);
    }

    [Fact]
    public async Task A_folder_that_is_not_there_has_no_cover()
    {
        await using var lib = await FolderLib.NewAsync();
        Assert.Empty(await LibraryCounts.CoversAsync(lib.Db, lib.Folders.Tree, [42], true, Ct));
    }

    [Fact]
    public async Task Cancelled_reads_stop()
    {
        await using var lib = await FolderLib.NewAsync();
        await lib.Create("top");
        var cancelled = new CancellationToken(canceled: true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LibraryCounts.PlacesAsync(lib.Db, cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LibraryCounts.FoldersAsync(lib.Db, lib.Folders.Tree, true, cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LibraryCounts.CoversAsync(lib.Db, lib.Folders.Tree, [1], true, cancelled));
    }

    [Fact]
    public async Task Folder_counts_equal_the_search()
    {
        await using var lib = await FolderLib.NewAsync();
        var files = SearchSeed.InsertMany(lib.Db, 150, (_, _) => { });
        var random = new Random(6);
        for (var round = 0; round < 200; round++)
        {
            var folders = random.Next(1, 9);
            var statuses = new[] { "inbox", "archived", "trashed" };
            lib.Execute("DELETE FROM folders");
            lib.Execute($"UPDATE files SET status = 'inbox', imported_at = abs(id * {random.Next(1, 1000)}) % 97");
            foreach (var status in statuses.Skip(1))
            {
                var picked = files.Where(_ => random.Next(5) == 0).ToArray();
                if (picked.Length > 0) lib.Execute($"UPDATE files SET status = '{status}' WHERE id IN ({string.Join(',', picked)})");
            }

            var ids = new List<long>();
            for (var i = 0; i < folders; i++)
            {
                var parent = ids.Count == 0 || random.Next(3) == 0 ? "NULL" : ids[random.Next(ids.Count)].ToString(System.Globalization.CultureInfo.InvariantCulture);
                var id = round * 100L + i + 1;
                lib.Execute($"INSERT INTO folders(id, kind, parent_id, name, name_key, position, created_at) VALUES ({id}, 'manual', {parent}, 'f{i}', 'f{i}', {i}, 0)");
                ids.Add(id);
                var share = random.Next(1, 40);
                var inside = files.Where(_ => random.Next(share) == 0).ToArray();
                if (inside.Length > 0)
                    lib.Execute($"INSERT INTO folder_files(folder_id, file_id, position, added_at) SELECT {id}, value, key, 0 FROM json_each('[{string.Join(',', inside)}]')");
            }

            FolderTree tree;
            using (var c = lib.Db.OpenReader())
            using (var tx = c.BeginTransaction(deferred: true))
                tree = FolderRows.Load(c, tx);
            var search = new SearchEngine(lib.Db, new TagIndex(lib.Db, capBytes: 0) { Folders = tree });
            foreach (var with in new[] { true, false })
            {
                var counts = await LibraryCounts.FoldersAsync(lib.Db, tree, with, Ct);
                var covers = await LibraryCounts.CoversAsync(lib.Db, tree, ids, with, Ct);
                // Both ways of looking for a cover: the folder's rows, and the files from the newest on.
                Assert.Equal(covers, await LibraryCounts.CoversAsync(lib.Db, tree, ids, with, walkAbove: 0, Ct));
                Assert.Equal(ids.Count, counts.Count);
                foreach (var id in ids)
                {
                    var found = new List<long>();
                    var request = new SearchRequest(null, LibraryView.All, SortOrder.Default, new FolderScope(id, with));
                    await foreach (var chunk in search.StreamIdsAsync(request, Ct)) found.AddRange(chunk);
                    Assert.True(found.Count == counts[id], $"round {round}, folder {id}, with {with}: {found.Count} found, {counts[id]} counted");
                    Assert.True((found.Count > 0 ? found[0] : (long?)null) == (covers.TryGetValue(id, out var cover) ? cover : null),
                        $"round {round}, folder {id}, with {with}: the cover");
                }
            }
        }
    }
}

public sealed class LibraryCountsCancelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A table of the reading is replaced by a view that takes far longer than the test waits and yields nothing.
    [Theory]
    [InlineData("places", "files", "n AS id, 'inbox' AS status")]
    [InlineData("folders", "folder_files", "n AS folder_id, n AS file_id")]
    [InlineData("covers", "folder_files", "n AS folder_id, n AS file_id")]
    public async Task Cancelling_interrupts_the_statement_that_runs(string reading, string table, string columns)
    {
        await using var lib = await FolderLib.NewAsync();
        var folder = await lib.Create("top");
        var tree = lib.Folders.Tree;
        lib.Execute($"""
            ALTER TABLE {table} RENAME TO away;
            CREATE VIEW {table} AS WITH RECURSIVE r(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM r WHERE n < 300000000)
                SELECT {columns} FROM r WHERE n < 0
            """);
        using var cancel = new CancellationTokenSource();
        Task read = reading switch
        {
            "places" => LibraryCounts.PlacesAsync(lib.Db, cancel.Token),
            "folders" => LibraryCounts.FoldersAsync(lib.Db, tree, withSubfolders: false, cancel.Token),
            _ => LibraryCounts.CoversAsync(lib.Db, tree, [folder], false, cancel.Token),
        };
        await Task.Delay(300, Ct);   // into the statement
        Assert.False(read.IsCompleted);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(5), Ct));
    }
}

/// <summary><see cref="Curio.Data.Sql.WriteQueue.CountedRowsWritten"/>, by which the sidebar hears of every writer.</summary>
public sealed class CountedRowsWrittenTests
{
    [Theory]
    [InlineData("UPDATE files SET status = 'trashed'", true)]
    [InlineData("DELETE FROM files", true)]
    [InlineData("DELETE FROM files WHERE id > 0", true)]
    [InlineData("INSERT INTO file_names(file_id, name, source, first_seen) SELECT id, 'x', 'import', 0 FROM files", true)]
    [InlineData("INSERT INTO tags(group_id, name, sort_key, display, created_at) SELECT id, 'new', 'new', 'new', 0 FROM tag_groups LIMIT 1", true)]
    [InlineData("DELETE FROM tags WHERE name = 'old'", true)]
    // What the match counts and the tag box write changes none of the numbers.
    [InlineData("UPDATE tags SET match_count = 3, last_used = 4", false)]
    [InlineData("UPDATE files SET rating = 1 WHERE id = -1", false)]
    [InlineData("INSERT INTO jobs(type, payload, state, priority, created_at, updated_at) VALUES ('x', '{}', 'queued', 0, 0, 0)", false)]
    public async Task Says_when_a_counted_row_was_written(string sql, bool told)
    {
        await using var lib = await FolderLib.NewAsync();
        lib.Files(2);
        TagSeed.Tag(lib.Db, "old");
        var times = 0;
        lib.Db.Writer.CountedRowsWritten += () => times++;

        lib.Execute(sql);

        Assert.Equal(told ? 1 : 0, times);
    }

    [Theory]
    [InlineData("UPDATE tags SET match_count = match_count + 1")]
    [InlineData("UPDATE jobs SET attempts = attempts + 1")]
    public async Task Makes_no_string_per_row(string sql)
    {
        await using var lib = await FolderLib.NewAsync();
        lib.Execute("""
            WITH RECURSIVE r(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM r WHERE n < 10000)
            INSERT INTO tags(group_id, name, sort_key, display, created_at)
            SELECT (SELECT min(id) FROM tag_groups), 't' || n, 't' || n, 't' || n, 0 FROM r
            """);
        lib.Execute("""
            WITH RECURSIVE r(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM r WHERE n < 10000)
            INSERT INTO jobs(type, payload, state, priority, created_at, updated_at) SELECT 'x', '{}', 'queued', 0, 0, 0 FROM r
            """);

        var allocated = await lib.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd(sql, tx);
            cmd.Prepare();
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Equal(10_000, cmd.ExecuteNonQuery());
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }, TestContext.Current.CancellationToken);

        Assert.True(allocated < 100_000, $"{allocated} bytes for 10,000 rows");
    }

    [Fact]
    public async Task Says_nothing_of_a_write_that_is_rolled_back_and_survives_a_listener_that_throws()
    {
        await using var lib = await FolderLib.NewAsync();
        lib.Files(1);
        var times = 0;
        lib.Db.Writer.CountedRowsWritten += () =>
        {
            times++;
            throw new InvalidOperationException("listener");
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => lib.Db.Writer.RunAsync<int>((c, tx) =>
        {
            using var cmd = c.Cmd("UPDATE files SET rating = 1", tx);
            cmd.ExecuteNonQuery();
            throw new InvalidOperationException("rolled back");
        }, TestContext.Current.CancellationToken));
        Assert.Equal(0, times);

        lib.Execute("UPDATE files SET rating = 2");
        Assert.Equal(1, times);
    }
}
