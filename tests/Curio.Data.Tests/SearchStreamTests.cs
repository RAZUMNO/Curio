using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Curio.Core.Search;
using Curio.Data.Migrations;
using Curio.Data.Library;
using Curio.Data.Search;
using Curio.Data.Sql;

namespace Curio.Data.Tests;

/// <summary>2,000 seeded rows with many ties and nulls, shared by the ordering and plan cases.</summary>
public sealed class KeysetLibrary : IAsyncLifetime
{
    public const int Rows = 2_000;
    private TempDir _tmp = null!;
    public LibrarySession Session { get; private set; } = null!;
    public SearchEngine Engine { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        _tmp = new TempDir();
        Session = await SearchTestKit.NewLibrary(_tmp);
        Engine = new SearchEngine(Session.Db);
        SearchSeed.InsertMany(Session.Db, Rows, (f, i) =>
        {
            f.Status = (i % 10) switch { < 5 => "inbox", < 7 => "archived", _ => "trashed" };
            f.ImportedAt = 1_800_000_000_000 + i / 7;                         // groups of seven share a time
            f.Size = (i * 37 % 13) * 1_000L;                                  // thirteen distinct sizes
            if (i % 5 == 0) { f.Width = null; f.Height = null; }              // no resolution
            else if (i % 11 == 0) { f.Width = null; f.Height = 20; }          // half of one: still no resolution
            else { f.Width = 10 + i % 7; f.Height = 10 + i % 3; }             // many equal products
            f.DurationMs = i % 3 == 0 ? null : i % 9 * 1_000L;                // a third without
        });
    }

    public async ValueTask DisposeAsync()
    {
        await Session.DisposeAsync();
        _tmp.Dispose();
    }
}

public class SearchStreamTests(KeysetLibrary lib) : IClassFixture<KeysetLibrary>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string ViewWhere(LibraryView v) => v switch
    {
        LibraryView.Inbox => "status = 'inbox'",
        LibraryView.All => "status <> 'trashed'",
        _ => "status = 'trashed'",
    };

    /// <summary>The key as SQLite orders it by itself: NULL sorts first ascending and last descending, as the compiler's -1 does.</summary>
    private static string RawKey(SortKey k) => k switch
    {
        SortKey.Imported => "imported_at",
        SortKey.Size => "size",
        SortKey.Resolution => "width * height",
        _ => "duration_ms",
    };

    public static TheoryData<LibraryView, SortKey, bool> AllOrders()
    {
        var data = new TheoryData<LibraryView, SortKey, bool>();
        foreach (var view in Enum.GetValues<LibraryView>())
            foreach (var key in Enum.GetValues<SortKey>())
                foreach (var desc in new[] { true, false })
                    data.Add(view, key, desc);
        return data;
    }

    [Theory]
    [MemberData(nameof(AllOrders))]
    public async Task Keyset_order_matches_full_sort(LibraryView view, SortKey key, bool descending)
    {
        var dir = descending ? "DESC" : "ASC";
        List<long> expected = [];
        using (var c = lib.Session.Db.OpenReader())
        using (var cmd = c.Cmd($"SELECT id FROM files WHERE {ViewWhere(view)} ORDER BY {RawKey(key)} {dir}, id {dir}"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read()) expected.Add(r.GetInt64(0));
        }

        Assert.True(expected.Count > SearchEngine.FirstChunk, "the case must cross a chunk boundary");

        var chunks = new List<int>();
        var actual = new List<long>();
        await foreach (var chunk in lib.Engine.StreamIdsAsync(new SearchRequest(null, view, new SortOrder(key, descending)), Ct))
        {
            chunks.Add(chunk.Length);
            actual.AddRange(chunk);
        }

        Assert.Equal(expected, actual);
        Assert.Equal([SearchEngine.FirstChunk, expected.Count - SearchEngine.FirstChunk], chunks);
    }

    [Fact]
    public async Task A_query_filters_inside_the_keyset_stream()
    {
        var query = SearchTestKit.Parse("width:>=12 type:image");
        var request = new SearchRequest(query, LibraryView.All, new SortOrder(SortKey.Size, false));
        List<long> expected = [];
        using (var c = lib.Session.Db.OpenReader())
        using (var cmd = c.Cmd("SELECT id FROM files WHERE status <> 'trashed' AND width >= 12 AND mime LIKE 'image/%' ORDER BY size, id"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read()) expected.Add(r.GetInt64(0));
        }

        Assert.True(expected.Count > SearchEngine.FirstChunk);
        Assert.Equal(expected, await SearchTestKit.Collect(lib.Engine, request, Ct));
    }

    [Fact]
    public async Task An_empty_result_yields_no_chunks()
    {
        var request = new SearchRequest(SearchTestKit.Parse("name:nothing_named_this"), LibraryView.All, SortOrder.Default);
        Assert.Empty(await SearchTestKit.Collect(lib.Engine, request, Ct));
        await foreach (var _ in lib.Engine.StreamIdsAsync(request, Ct)) Assert.Fail("no chunk expected");
    }

    [Theory]
    [MemberData(nameof(AllOrders))]
    public void Query_plans_use_indexes(LibraryView view, SortKey key, bool descending)
    {
        var request = new SearchRequest(null, view, new SortOrder(key, descending));
        using var c = lib.Session.Db.OpenReader();
        foreach (var seek in new[] { false, true })
        {
            var (sql, _) = SearchEngine.BuildStatement(request, seek);
            Assert.DoesNotContain("OFFSET", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("BEGIN", sql, StringComparison.OrdinalIgnoreCase);
            var plan = QueryPlan(c, sql);
            var text = $"{view}/{key}/{(descending ? "desc" : "asc")}/{(seek ? "seek" : "first")}:\n{string.Join("\n", plan)}\n{sql}";
            Assert.True(plan.Any(l => Regex.IsMatch(l, @"^(SCAN|SEARCH) files USING (COVERING )?INDEX ")), text);
            Assert.DoesNotContain(plan, l => l.Contains("TEMP B-TREE", StringComparison.Ordinal));
            if (seek) Assert.True(plan.Any(l => l.StartsWith("SEARCH files USING", StringComparison.Ordinal)), "the seek must be a range search, not a scan from the start:\n" + text);
        }
    }

    /// <summary>The detail lines of <c>EXPLAIN QUERY PLAN</c>, every parameter bound to 1.</summary>
    private static List<string> QueryPlan(SqliteConnection c, string sql)
    {
        using var cmd = c.Cmd("EXPLAIN QUERY PLAN " + sql);
        foreach (var p in Regex.Matches(sql, @"\$\w+").Select(m => m.Value).Distinct()) cmd.P(p, 1);
        using var r = cmd.ExecuteReader();
        var lines = new List<string>();
        while (r.Read()) lines.Add(r.GetString(3));
        return lines;
    }

    [Fact]
    public async Task Cancel_stops_between_chunks()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using var e = lib.Engine.StreamIdsAsync(new SearchRequest(null, LibraryView.All, SortOrder.Default), cts.Token).GetAsyncEnumerator(cts.Token);
        Assert.True(await e.MoveNextAsync());
        Assert.Equal(SearchEngine.FirstChunk, e.Current.Length);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await e.MoveNextAsync());
    }

    [Fact]
    public async Task A_token_cancelled_before_the_start_runs_no_statement()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in lib.Engine.StreamIdsAsync(new SearchRequest(null, LibraryView.All, SortOrder.Default), cts.Token)) { }
        });
    }

    [Fact]
    public async Task Cancel_interrupts_a_running_statement()
    {
        // A statement that never ends by itself: only an interrupt stops it.
        const string Forever = "WITH RECURSIVE r(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM r) SELECT n, n FROM r WHERE n < 0";
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromMilliseconds(300));
        var clock = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Run(() => SearchEngine.ReadChunk(lib.Session.Db, Forever, [], cts.Token), Ct));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"the statement ran {clock.Elapsed} after the cancel");
        // The connection it used is usable again.
        Assert.NotEmpty(await SearchTestKit.Collect(lib.Engine, new SearchRequest(null, LibraryView.All, SortOrder.Default), Ct));
    }
}

public class SearchStreamLibraryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Chunk_sizes_are_512_then_32768()
    {
        using var tmp = new TempDir();
        await using var s = await SearchTestKit.NewLibrary(tmp);
        SearchSeed.InsertMany(s.Db, 40_000, (f, i) => f.ImportedAt = 1_800_000_000_000L + i);   // one transaction
        var engine = new SearchEngine(s.Db);

        var sizes = new List<int>();
        var ids = new List<long>();
        await foreach (var chunk in engine.StreamIdsAsync(new SearchRequest(null, LibraryView.Inbox, SortOrder.Default), Ct))
        {
            sizes.Add(chunk.Length);
            ids.AddRange(chunk);
        }

        Assert.Equal([512, 32_768, 6_720], sizes);
        Assert.Equal(40_000, ids.Distinct().Count());
        Assert.Equal(ids.OrderByDescending(i => i), ids);   // imported_at rose with the id: newest first is highest id first
    }

    [Fact]
    public async Task A_stream_holds_no_reader_between_chunks()
    {
        using var tmp = new TempDir();
        await using var db = new SqliteDatabase(tmp.File("stream.db"), TimeSpan.FromMilliseconds(500));
        using (var c = db.OpenReader()) Migrator.Migrate(c, "Curio.Data.Migrations.Library.", null);
        SearchSeed.InsertMany(db, 1_500, (f, i) => f.Size = i);
        var engine = new SearchEngine(db);

        await using var e = engine.StreamIdsAsync(new SearchRequest(null, LibraryView.Inbox, new SortOrder(SortKey.Size, false)), Ct).GetAsyncEnumerator(Ct);
        Assert.True(await e.MoveNextAsync());
        Assert.Equal(512, e.Current.Length);

        // Between chunks no connection (and so no read transaction) is open: a checkpoint can truncate the log, and the
        // database can be disposed at once (it waits for open readers) while the stream is paused.
        using (var c = db.OpenReader())
        using (var cmd = c.Cmd("PRAGMA wal_checkpoint(TRUNCATE)"))
        using (var r = cmd.ExecuteReader())
        {
            Assert.True(r.Read());
            Assert.Equal(0, r.GetInt32(0));   // not busy
        }

        await db.DisposeAsync();
        await Assert.ThrowsAnyAsync<Exception>(async () => await e.MoveNextAsync());   // the next chunk finds the database closed
    }
}
