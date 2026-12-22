using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Curio.Core.Search;
using Curio.Data.Library;
using Curio.Data.Search;
using Curio.Data.Sql;

namespace Curio.Data.Tests;

/// <summary>
/// A hash search finds its file by index in every view and sort: no statement reads the whole <c>files</c> table
/// (<c>SCAN files</c>), which a library of a million files would feel on every keystroke.
/// </summary>
public sealed class SearchHashPlanTests : IAsyncLifetime
{
    private const string Hex32 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private TempDir _tmp = null!;
    private LibrarySession _session = null!;

    public async ValueTask InitializeAsync()
    {
        _tmp = new TempDir();
        _session = await SearchTestKit.NewLibrary(_tmp);
        SearchSeed.InsertMany(_session.Db, 50, (f, i) => f.Status = i % 3 == 0 ? "trashed" : i % 3 == 1 ? "inbox" : "archived");
    }

    public async ValueTask DisposeAsync()
    {
        await _session.DisposeAsync();
        _tmp.Dispose();
    }

    public static TheoryData<string, LibraryView, SortKey, bool> Cases()
    {
        var data = new TheoryData<string, LibraryView, SortKey, bool>();
        foreach (var predicate in new[] { "md5:" + Hex32[..32], "sha256:" + Hex32, "pixel:" + Hex32 })
            foreach (var view in Enum.GetValues<LibraryView>())
                foreach (var key in new[] { SortKey.Imported, SortKey.Size })
                    foreach (var seek in new[] { false, true })
                        data.Add(predicate, view, key, seek);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_hash_search_never_scans_the_files_table(string predicate, LibraryView view, SortKey key, bool seek)
    {
        var request = new SearchRequest(SearchTestKit.Parse(predicate), view, new SortOrder(key, true));
        var (sql, _) = SearchEngine.BuildStatement(request, seek);
        using var c = _session.Db.OpenReader();
        var plan = QueryPlan(c, sql);
        var text = $"{predicate} {view}/{key}/{(seek ? "seek" : "first")}:\n{string.Join("\n", plan)}\n{sql}";
        AssertSeeksOnly(plan, text);
    }

    [Theory]
    [InlineData("md5:" + "0123456789abcdef0123456789abcdef" + " inbox")]
    [InlineData("md5:" + "0123456789abcdef0123456789abcdef" + " type:image -archived")]
    [InlineData("pixel:" + Hex32 + " (name:abc | type:image)")]
    public void A_hash_search_with_other_terms_still_seeks(string query)
    {
        foreach (var view in Enum.GetValues<LibraryView>())
        {
            var (sql, _) = SearchEngine.BuildStatement(new SearchRequest(SearchTestKit.Parse(query), view, SortOrder.Default), seek: false);
            using var c = _session.Db.OpenReader();
            var plan = QueryPlan(c, sql);
            AssertSeeksOnly(plan, $"{query} / {view}:\n{string.Join("\n", plan)}\n{sql}");
        }
    }

    [Fact]
    public void A_pixel_search_uses_the_pixel_index()
    {
        var (sql, _) = SearchEngine.BuildStatement(new SearchRequest(SearchTestKit.Parse("pixel:" + Hex32), LibraryView.All, SortOrder.Default), seek: false);
        using var c = _session.Db.OpenReader();
        Assert.Contains(QueryPlan(c, sql), l => l.StartsWith("SEARCH files USING COVERING INDEX ix_files_pixel", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_sha256_search_finds_a_linked_file_and_a_stored_one_and_a_deleted_hash_is_not_deleted_while_either_exists()
    {
        var shaStored = SearchTestKit.Bytes(0xA1, 32);
        var shaLinked = SearchTestKit.Bytes(0xA2, 32);
        var stored = SearchSeed.Insert(_session.Db, f => f.Sha256 = shaStored);
        var linked = SearchSeed.Insert(_session.Db, f => { f.Sha256 = shaLinked; f.Storage = "linked"; });
        var engine = new SearchEngine(_session.Db);
        Assert.Equal([stored], await SearchTestKit.Collect(engine, "sha256:" + Convert.ToHexStringLower(shaStored), LibraryView.All, TestContext.Current.CancellationToken));
        Assert.Equal([linked], await SearchTestKit.Collect(engine, "sha256:" + Convert.ToHexStringLower(shaLinked), LibraryView.Inbox, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(linked, await SearchTestKit.Collect(engine, "-sha256:" + Convert.ToHexStringLower(shaLinked), LibraryView.All, TestContext.Current.CancellationToken));

        SearchSeed.KnownHash(_session.Db, "sha256", shaLinked, "deleted", null, null, 5);
        var query = SearchTestKit.Parse("sha256:" + Convert.ToHexStringLower(shaLinked));
        Assert.Empty(await engine.DeletedHashesAsync(query, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(HashAlgoFilter.Md5)]
    [InlineData(HashAlgoFilter.Sha256)]
    [InlineData(HashAlgoFilter.Pixel)]
    public void The_deleted_hash_lookup_never_scans_the_files_table(HashAlgoFilter algo)
    {
        using var c = _session.Db.OpenReader();
        var plan = QueryPlan(c, SearchEngine.DeletedHashSql(algo));
        AssertSeeksOnly(plan, string.Join("\n", plan));
    }

    /// <summary>
    /// Every read of <c>files</c> is a seek by a hash index or by id. A walk of the sort index (a <c>SCAN</c>, or a
    /// <c>SEARCH … (status=?)</c> over a whole view) reads every file of the view until the LIMIT is met.
    /// </summary>
    private static void AssertSeeksOnly(List<string> plan, string text)
    {
        var reads = plan.Where(l => Regex.IsMatch(l, @"^(SCAN|SEARCH) files\b")).ToList();
        Assert.NotEmpty(reads);
        Assert.True(reads.All(l => Regex.IsMatch(l, @"USING (COVERING )?INDEX (ix_files_md5|ux_files_sha256_store|ix_files_sha256_linked|ix_files_pixel) |USING INTEGER PRIMARY KEY")), text);
    }

    /// <summary>The detail lines of <c>EXPLAIN QUERY PLAN</c>, every parameter bound to a 32-byte blob (the hash).</summary>
    private static List<string> QueryPlan(SqliteConnection c, string sql)
    {
        using var cmd = c.Cmd("EXPLAIN QUERY PLAN " + sql);
        foreach (var p in Regex.Matches(sql, @"\$\w+").Select(m => m.Value).Distinct())
            cmd.P(p, p is "$limit" or "$k" or "$id" ? 1L : SearchTestKit.Bytes(7, 16));
        using var r = cmd.ExecuteReader();
        var lines = new List<string>();
        while (r.Read()) lines.Add(r.GetString(3));
        return lines;
    }
}
