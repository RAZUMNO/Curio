using Microsoft.Data.Sqlite;
using Curio.Core.Search;
using Curio.Data.Library;
using Curio.Data.Search;
using Curio.Data.Sql;
using Curio.Media.Files;

namespace Curio.Data.Tests;

/// <summary>Helpers shared by the search tests.</summary>
internal static class SearchTestKit
{
    public static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    public static SearchNode? Parse(string text)
    {
        var r = SearchParser.Parse(text, Now, TimeZoneInfo.Utc);
        Assert.True(r.Chips.All(c => c.ErrorCode is null), $"'{text}' does not parse: {string.Join(",", r.Chips.Select(c => c.ErrorCode))}");
        return r.Query;
    }

    public static Task<LibrarySession> NewLibrary(TempDir tmp) => LibrarySession.CreateAsync(tmp.Path, new FakeClock(1_000), new FileStore());

    public static async Task<List<long>> Collect(ISearchEngine engine, SearchRequest request, CancellationToken ct)
    {
        var ids = new List<long>();
        await foreach (var chunk in engine.StreamIdsAsync(request, ct)) ids.AddRange(chunk);
        return ids;
    }

    public static Task<List<long>> Collect(ISearchEngine engine, string query, LibraryView view, CancellationToken ct) =>
        Collect(engine, new SearchRequest(Parse(query), view, SortOrder.Default), ct);

    public static byte[] Bytes(byte fill, int length) => Enumerable.Repeat(fill, length).ToArray();

    public static string Hex(byte fill, int length) => Convert.ToHexStringLower(Bytes(fill, length));

    public static long Ms(int y, int m, int d, int h = 0) => new DateTimeOffset(y, m, d, h, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
}

/// <summary>The predicate matrix over one small seeded library, shared by every case.</summary>
public sealed class PredicateLibrary : IAsyncLifetime
{
    private TempDir _tmp = null!;
    public LibrarySession Session { get; private set; } = null!;
    public SearchEngine Engine { get; private set; } = null!;
    public Dictionary<long, string> Labels { get; } = [];

    public async ValueTask InitializeAsync()
    {
        _tmp = new TempDir();
        Session = await SearchTestKit.NewLibrary(_tmp);
        Engine = new SearchEngine(Session.Db);
        var pixel = SearchTestKit.Bytes(0x77, 32);
        // label, mime, ext, width, height, duration ms, frames, size, status, imported (day of Dec 2026), names
        (string, string, string, long?, long?, long?, long?, long, string, int, string[])[] rows =
        [
            ("a", "image/png", "png", 800, 600, null, null, 2_000_000, "inbox", 1, ["Holiday Photo.PNG"]),
            ("b", "image/jpeg", "jpg", 1920, 1080, null, null, 500_000, "inbox", 2, ["sunset.jpg"]),
            ("c", "image/svg+xml", "svg", 100, 100, null, null, 4_000, "inbox", 3, ["logo_v2.svg"]),
            ("d", "image/gif", "gif", 320, 240, 2_000, 10, 300_000, "archived", 4, ["funny cat.gif", "reaction.gif"]),
            ("e", "image/gif", "gif", 64, 64, null, 1, 10_000, "inbox", 5, ["dot.gif"]),
            ("f", "video/mp4", "mp4", 1920, 1080, 30_000, null, 10_485_760, "inbox", 6, ["clip.mp4"]),
            ("g", "video/webm", "webm", 1280, 720, 29_700, null, 2_097_152, "archived", 7, ["talk.webm"]),
            ("h", "video/x-matroska", "mkv", null, null, null, null, 1_572_864, "inbox", 8, ["broken.mkv"]),
            ("i", "image/png", "png", 800, 600, null, null, 150, "trashed", 9, ["old.png"]),
            ("j", "image/jpeg", "jpg", 4000, 3000, null, null, 5_000_000, "archived", 10, ["print.jpg"]),
        ];
        for (var n = 0; n < rows.Length; n++)
        {
            var (label, mime, ext, w, h, dur, fc, size, status, day, names) = rows[n];
            var index = n;
            var id = SearchSeed.Insert(Session.Db, f =>
            {
                f.Mime = mime; f.Ext = ext; f.Width = w; f.Height = h; f.DurationMs = dur; f.FrameCount = fc; f.Size = size; f.Status = status;
                f.ImportedAt = SearchTestKit.Ms(2026, 12, day, 10);
                f.Sha256 = SearchTestKit.Bytes((byte)(0x10 + index), 32);
                f.Md5 = SearchTestKit.Bytes((byte)(0x20 + index), 16);
                if (label is "a" or "b") f.PixelHash = pixel;   // a and b share their pixels
                f.Names.AddRange(names);
            });
            Labels[id] = label;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Session.DisposeAsync();
        _tmp.Dispose();
    }

    public async Task<string> Find(string query, LibraryView view = LibraryView.All, CancellationToken ct = default)
    {
        var ids = await SearchTestKit.Collect(Engine, query, view, ct);
        return string.Join(",", ids.Select(i => Labels[i]).Order());
    }
}

public class SearchEngineTests(PredicateLibrary lib) : IClassFixture<PredicateLibrary>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string, string> Cases() => new()
    {
        { "", "a,b,c,d,e,f,g,h,j" },
        { "type:image", "a,b,c,e,j" },
        { "type:animation", "d" },
        { "type:video", "f,g,h" },
        { "type:png", "a" },
        { "type:jpg", "b,j" },
        { "type:jpeg", "b,j" },
        { "type:gif", "d,e" },
        { "width:>1000", "b,f,g,j" },
        { "width:800", "a" },
        { "width:<=100", "c,e" },
        { "height:<=240", "c,d,e" },
        { "size:>1mb", "a,f,g,h,j" },
        { "size:2mb", "a,g,h" },
        { "size:<5kb", "c" },
        { "duration:30s", "f,g" },
        { "duration:>=2s", "d,f,g" },
        { "duration:<1m", "d,f,g" },
        { "inbox", "a,b,c,e,f,h" },
        { "archived", "d,g,j" },
        { "trashed", "" },
        { "imported:2026-12-03", "c" },
        { "-type:image", "d,f,g,h" },
        { "(type:video | type:animation)", "d,f,g,h" },
        { "type:image width:>1000", "b,j" },
        { "(width:>1000 | height:<100) archived", "g,j" },
        { "-(archived | type:video)", "a,b,c,e" },
        { "name:holiday", "a" },
        { "name:OLIDAY", "a" },
        { "name:\"funny cat\"", "d" },
        { "name:reaction", "d" },
        { "name:mp", "f" },
        { "name:MP", "f" },
        { "name:.gif", "d,e" },
        { "name:nothing_like_it", "" },
        { "cat", "" },
        { "type:image cat", "" },
        { "(type:image | cat)", "a,b,c,e,j" },
        { "-cat", "a,b,c,d,e,f,g,h,j" },
        { "-width:>1000", "a,c,d,e,h" },          // a file without a width is not "wider than 1000", so the negation has it
        { "-duration:>0", "a,b,c,e,h,j" },
        { "-type:animation", "a,b,c,e,f,g,h,j" },
        { "sha256:" + SearchTestKit.Hex(0x10, 32), "a" },
        { "md5:" + SearchTestKit.Hex(0x21, 16), "b" },
        { "pixel:" + SearchTestKit.Hex(0x77, 32), "a,b" },
        { "sha256:" + SearchTestKit.Hex(0x10, 32) + " type:video", "" },
        { "-pixel:" + SearchTestKit.Hex(0x77, 32), "c,d,e,f,g,h,j" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Each_predicate_matches_expected_ids(string query, string expected) =>
        Assert.Equal(expected, await lib.Find(query, LibraryView.All, Ct));

    [Fact]
    public async Task Views_pick_their_statuses_and_intersect_with_status_predicates()
    {
        Assert.Equal("a,b,c,e,f,h", await lib.Find("", LibraryView.Inbox, Ct));
        Assert.Equal("a,b,c,d,e,f,g,h,j", await lib.Find("", LibraryView.All, Ct));
        Assert.Equal("i", await lib.Find("", LibraryView.Trash, Ct));
        Assert.Equal("", await lib.Find("archived", LibraryView.Inbox, Ct));     // Inbox + archived = nothing
        Assert.Equal("i", await lib.Find("trashed", LibraryView.Trash, Ct));
        Assert.Equal("", await lib.Find("trashed", LibraryView.All, Ct));
        Assert.Equal("i", await lib.Find("type:png", LibraryView.Trash, Ct));
        Assert.Equal("d,g,j", await lib.Find("archived", LibraryView.All, Ct));
    }

    [Fact]
    public async Task Imported_ranges_are_half_open_and_open_ended()
    {
        const long Hour = 3600L * 1000;
        var day = SearchTestKit.Ms(2026, 12, 3);   // c was imported at 10:00 on it, d at 10:00 the next day
        async Task<string> Find(long from, long to)
        {
            var query = new AndNode([new PredicateNode(new ImportedPredicate(from, to))]);
            var ids = await SearchTestKit.Collect(lib.Engine, new SearchRequest(query, LibraryView.All, SortOrder.Default), Ct);
            return string.Join(",", ids.Select(i => lib.Labels[i]).Order());
        }

        Assert.Equal("c", await Find(day, day + 24 * Hour));
        Assert.Equal("", await Find(day + 24 * Hour, day + 34 * Hour));                  // [Dec 4 00:00, Dec 4 10:00): d is at 10:00, excluded
        Assert.Equal("d", await Find(day + 24 * Hour, day + 34 * Hour + 1));
        Assert.Equal("c", await Find(day + 10 * Hour, day + 10 * Hour + 1));             // from is inclusive
        Assert.Equal("h,j", await Find(SearchTestKit.Ms(2026, 12, 8), long.MaxValue));   // open end (i is trashed)
        Assert.Equal("a,b", await Find(long.MinValue, SearchTestKit.Ms(2026, 12, 3)));
        Assert.Equal("a,b,c,d,e,f,g,h,j", await Find(long.MinValue, long.MaxValue));
    }

    [Fact]
    public async Task Null_columns_never_match_a_comparison()
    {
        // h has no width, height or duration.
        foreach (var q in new[] { "width:>0", "width:<100000", "width:0", "height:>=0", "duration:>0", "duration:<1h", "duration:0s" })
            Assert.DoesNotContain("h", (await lib.Find(q, LibraryView.All, Ct)).Split(','));
    }

    [Fact]
    public async Task Bare_word_matches_nothing()
    {
        Assert.Equal("", await lib.Find("cat", LibraryView.All, Ct));
        Assert.Equal("", await lib.Find("cat dog", LibraryView.Inbox, Ct));
        Assert.Equal("a,b,c,e,f,h", await lib.Find("(cat | inbox)", LibraryView.All, Ct));
    }
}

public class SearchEngineLibraryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_decimal_in_a_size_or_duration_matches_at_the_typed_precision()
    {
        using var tmp = new TempDir();
        await using var s = await SearchTestKit.NewLibrary(tmp);
        const long Mb = 1L << 20;
        long At(double mb) => (long)(mb * Mb);
        var near = SearchSeed.Insert(s.Db, f => { f.Size = At(1.52); f.DurationMs = 1_254; });     // 1.52 MB, 1.254 s
        var exact = SearchSeed.Insert(s.Db, f => { f.Size = At(1.5); f.DurationMs = 1_250; });
        var far = SearchSeed.Insert(s.Db, f => { f.Size = At(1.9); f.DurationMs = 1_900; });
        var whole = SearchSeed.Insert(s.Db, f => { f.Size = At(2.0); f.DurationMs = 2_000; });
        var engine = new SearchEngine(s.Db);

        async Task<List<long>> Find(string query) => (await SearchTestKit.Collect(engine, query, LibraryView.All, Ct)).Order().ToList();
        Assert.Equal([near, exact], await Find("size:1.5mb"));                       // 1.5 ± 0.05 MB: not 1.9, not 2.0
        Assert.Equal([exact], await Find("size:1.50mb"));                            // ± 0.005 MB
        Assert.Equal([near, exact, far, whole], await Find("size:2mb"));             // a whole number keeps the unit: 1.5 up to 2.5 MB
        Assert.Equal([near, exact], await Find("duration:1.25s"));                   // 1.25 ± 0.005 s
        Assert.Equal([far], await Find("duration:1.9s"));
        Assert.Equal([far, whole], await Find("duration:2s"));                      // a whole number: 1.5 up to 2.5 s
    }

    [Fact]
    public async Task Hash_predicates_follow_known_hashes()
    {
        using var tmp = new TempDir();
        await using var s = await SearchTestKit.NewLibrary(tmp);
        var px = SearchTestKit.Bytes(0x55, 32);
        var a = SearchSeed.Insert(s.Db, f => f.Sha256 = SearchTestKit.Bytes(1, 32));
        var b = SearchSeed.Insert(s.Db, f => f.Sha256 = SearchTestKit.Bytes(2, 32));
        var c = SearchSeed.Insert(s.Db, f => { f.Sha256 = SearchTestKit.Bytes(3, 32); f.PixelHash = px; });
        var d = SearchSeed.Insert(s.Db, f => { f.Sha256 = SearchTestKit.Bytes(4, 32); f.PixelHash = px; });
        var e = SearchSeed.Insert(s.Db, f => { f.Sha256 = SearchTestKit.Bytes(5, 32); f.Md5 = SearchTestKit.Bytes(0xEE, 16); });

        SearchSeed.KnownHash(s.Db, "sha256", SearchTestKit.Bytes(0x91, 32), "in_library", a, null, 10);       // bytes the library once held under another name
        SearchSeed.KnownHash(s.Db, "sha256", SearchTestKit.Bytes(0x92, 32), "same_pixels", a, null, 10);      // other bytes, the kept copy is a
        SearchSeed.KnownHash(s.Db, "sha256", SearchTestKit.Bytes(0x93, 32), "replaced", null, b, 10);         // replaced by b
        SearchSeed.KnownHash(s.Db, "sha256", SearchTestKit.Bytes(0x94, 32), "deleted", null, null, 10);
        SearchSeed.KnownHash(s.Db, "sha256", SearchTestKit.Bytes(0x95, 32), "ignored", null, null, 10);
        SearchSeed.KnownHash(s.Db, "sha256", SearchTestKit.Bytes(0x96, 32), "deleted", a, null, 10);          // a deleted row never matches, whatever it names
        SearchSeed.KnownHash(s.Db, "sha256", SearchTestKit.Bytes(0x97, 32), "in_library", null, null, 10);    // its file was purged
        SearchSeed.KnownHash(s.Db, "pixel", SearchTestKit.Bytes(0x98, 32), "in_library", e, null, 10);        // another algo with a 32-byte hash
        SearchSeed.KnownHash(s.Db, "md5", SearchTestKit.Bytes(0x99, 16), "same_pixels", e, null, 10);

        var engine = new SearchEngine(s.Db);
        async Task<List<long>> Find(string q) => (await SearchTestKit.Collect(engine, q, LibraryView.All, Ct)).Order().ToList();

        Assert.Equal([a], await Find("sha256:" + SearchTestKit.Hex(1, 32)));                  // the file's own column
        Assert.Equal([a], await Find("sha256:" + SearchTestKit.Hex(0x91, 32)));              // in_library row
        Assert.Equal([a], await Find("sha256:" + SearchTestKit.Hex(0x92, 32)));              // same_pixels → the kept copy
        Assert.Equal([b], await Find("sha256:" + SearchTestKit.Hex(0x93, 32)));              // replaced → the replacement
        Assert.Empty(await Find("sha256:" + SearchTestKit.Hex(0x94, 32)));                   // deleted
        Assert.Empty(await Find("sha256:" + SearchTestKit.Hex(0x95, 32)));                   // ignored
        Assert.Empty(await Find("sha256:" + SearchTestKit.Hex(0x96, 32)));                   // deleted naming a file
        Assert.Empty(await Find("sha256:" + SearchTestKit.Hex(0x97, 32)));                   // names no file
        Assert.Empty(await Find("sha256:" + SearchTestKit.Hex(0x98, 32)));                   // a pixel row is not a sha256
        Assert.Equal([e], await Find("pixel:" + SearchTestKit.Hex(0x98, 32)));
        Assert.Equal([c, d], await Find("pixel:" + SearchTestKit.Hex(0x55, 32)));            // every file with those pixels
        Assert.Equal([e], await Find("md5:" + SearchTestKit.Hex(0xEE, 16)));
        Assert.Equal([e], await Find("md5:" + SearchTestKit.Hex(0x99, 16)));
        Assert.Empty(await Find("sha256:" + SearchTestKit.Hex(0xAB, 32)));                   // unknown
        Assert.Equal([a, b], await Find("(sha256:" + SearchTestKit.Hex(0x93, 32) + " | sha256:" + SearchTestKit.Hex(1, 32) + ")"));

        // A negated hash keeps every file it does not name, also files without a pixel hash and rows that name no file.
        Assert.Equal([a, b, c, d, e], await Find("-sha256:" + SearchTestKit.Hex(0x97, 32)));
        Assert.Equal([a, b, e], await Find("-pixel:" + SearchTestKit.Hex(0x55, 32)));
        Assert.Equal([b, c, d, e], await Find("-sha256:" + SearchTestKit.Hex(0x92, 32)));
    }

    [Fact]
    public async Task Deleted_hashes_report_date_and_skip()
    {
        using var tmp = new TempDir();
        await using var s = await SearchTestKit.NewLibrary(tmp);
        var a = SearchSeed.Insert(s.Db, f => f.Sha256 = SearchTestKit.Bytes(1, 32));
        SearchSeed.Insert(s.Db, f => f.Sha256 = SearchTestKit.Bytes(0xD4, 32));
        SearchSeed.KnownHash(s.Db, "sha256", SearchTestKit.Bytes(0xD1, 32), "deleted", null, null, 5_000);
        SearchSeed.KnownHash(s.Db, "sha256", SearchTestKit.Bytes(0xD2, 32), "ignored", null, null, 7_000);
        SearchSeed.KnownHash(s.Db, "sha256", SearchTestKit.Bytes(0xD3, 32), "deleted", null, null, null);     // written before 0002
        SearchSeed.KnownHash(s.Db, "sha256", SearchTestKit.Bytes(0xD4, 32), "deleted", null, null, 8_000);    // a live file has these bytes
        SearchSeed.KnownHash(s.Db, "sha256", SearchTestKit.Bytes(0xD5, 32), "in_library", a, null, 9_000);    // not deleted
        SearchSeed.KnownHash(s.Db, "pixel", SearchTestKit.Bytes(0xD6, 32), "deleted", null, null, 9_500);
        SearchSeed.KnownHash(s.Db, "md5", SearchTestKit.Bytes(0xD7, 16), "ignored", null, null, 9_600);
        var engine = new SearchEngine(s.Db);

        var query = SearchTestKit.Parse(
            $"sha256:{SearchTestKit.Hex(0xD1, 32)} -sha256:{SearchTestKit.Hex(0xD2, 32)} (sha256:{SearchTestKit.Hex(0xD3, 32)} | pixel:{SearchTestKit.Hex(0xD6, 32)}) " +
            $"sha256:{SearchTestKit.Hex(0xD4, 32)} sha256:{SearchTestKit.Hex(0xD5, 32)} sha256:{SearchTestKit.Hex(0xEF, 32)} md5:{SearchTestKit.Hex(0xD7, 16)}");

        var notices = await engine.DeletedHashesAsync(query, Ct);

        Assert.Equal(
        [
            new DeletedHashNotice(HashAlgoFilter.Sha256, false, 5_000),
            new DeletedHashNotice(HashAlgoFilter.Sha256, true, 7_000),
            new DeletedHashNotice(HashAlgoFilter.Sha256, false, null),
            new DeletedHashNotice(HashAlgoFilter.Pixel, false, 9_500),
            new DeletedHashNotice(HashAlgoFilter.Md5, true, 9_600),
        ], notices);
        Assert.Empty(await engine.DeletedHashesAsync(null, Ct));
        Assert.Empty(await engine.DeletedHashesAsync(SearchTestKit.Parse("type:image name:abc"), Ct));
    }

    [Fact]
    public async Task Name_search_fts_and_like()
    {
        using var tmp = new TempDir();
        await using var s = await SearchTestKit.NewLibrary(tmp);
        var labels = new Dictionary<long, string>();
        foreach (var names in new[]
        {
            new[] { "Holiday Photo.png" }, new[] { "holiday2.png", "second arrival name.png" }, new[] { "50%_off\\sale.png" },
            new[] { "say \"hi\".png" }, new[] { "star*.png" }, new[] { "Fabric.png" }, new[] { "data_1.png" }, new[] { "it's.png" },
            new[] { "\u00C4\u00D6\u00DC.png" }, new[] { "plain.png" },
        })
            labels[SearchSeed.Insert(s.Db, f => f.Names.AddRange(names))] = names[0];
        var engine = new SearchEngine(s.Db);

        async Task<string> Find(string text)
        {
            var q = new AndNode([new PredicateNode(new NamePredicate(text))]);
            var ids = await SearchTestKit.Collect(engine, new SearchRequest(q, LibraryView.All, SortOrder.Default), Ct);
            return string.Join("|", ids.Select(i => labels[i]).Order(StringComparer.Ordinal));
        }

        // Three characters or more: the trigram index; case-insensitive.
        Assert.Equal("Holiday Photo.png|holiday2.png", await Find("olida"));
        Assert.Equal("Holiday Photo.png|holiday2.png", await Find("HOLIDAY"));
        Assert.Equal("holiday2.png", await Find("second arrival"));                    // any arrival name of the file
        Assert.Equal("50%_off\\sale.png", await Find("50%"));                          // wildcards are literal
        Assert.Equal("50%_off\\sale.png", await Find("%_o"));
        Assert.Equal("50%_off\\sale.png", await Find("\\sa"));
        Assert.Equal("", await Find("h%y"));
        Assert.Equal("", await Find("h_l"));
        Assert.Equal("", await Find("hol*"));
        Assert.Equal("star*.png", await Find("star*"));
        Assert.Equal("say \"hi\".png", await Find("\"hi\""));
        Assert.Equal("say \"hi\".png", await Find("y \"hi"));
        Assert.Equal("it's.png", await Find("it's"));
        Assert.Equal("\u00C4\u00D6\u00DC.png", await Find("\u00E4\u00F6\u00FC"));   // trigram folds Unicode case

        // One or two characters: LIKE with %, _ and \ escaped.
        Assert.Equal("50%_off\\sale.png", await Find("%"));
        Assert.Equal("50%_off\\sale.png|data_1.png", await Find("_"));
        Assert.Equal("50%_off\\sale.png", await Find("\\"));
        Assert.Equal("say \"hi\".png", await Find("\""));
        Assert.Equal("star*.png", await Find("*"));
        Assert.Equal("it's.png", await Find("'"));
        Assert.Equal("Fabric.png", await Find("ab"));
        Assert.Equal("Fabric.png", await Find("AB"));                                  // ASCII case-insensitive
        Assert.Equal("data_1.png", await Find("a_"));                                  // an underscore, not "any character"
        Assert.Equal("50%_off\\sale.png", await Find("%_"));                       // both characters, literally
        Assert.Equal("", await Find("_%"));
        Assert.Equal("", await Find("\\_"));
        Assert.Equal("\u00C4\u00D6\u00DC.png", await Find("\u00C4\u00D6"));            // a short non-ASCII name matches case-sensitively (documented)
        Assert.Equal("", await Find("\u00E4\u00F6"));
    }

    [Fact]
    public async Task Injection_attempts_are_inert()
    {
        using var tmp = new TempDir();
        await using var s = await SearchTestKit.NewLibrary(tmp);
        const string Hostile = "'; DROP TABLE files; --";
        var real = SearchSeed.Insert(s.Db, f => f.Names.Add(Hostile + ".png"));
        for (var i = 0; i < 3; i++) SearchSeed.Insert(s.Db, f => f.Names.Add($"file{i}.png"));
        var engine = new SearchEngine(s.Db);

        long Rows()
        {
            using var c = s.Db.OpenReader();
            return (long)c.Cmd("SELECT count(*) FROM files").RunScalar()!;
        }

        var found = await SearchTestKit.Collect(engine, "name:\"" + Hostile + "\"", LibraryView.All, Ct);
        Assert.Equal([real], found);
        Assert.Equal(4, Rows());

        // Hostile text through name predicates built directly (what no parser would produce included); none may throw or match.
        foreach (var text in new[]
        {
            "\"; DROP TABLE files; --", "\" OR 1=1 --", "\") OR (\"1\"=\"1", "x' OR '1'='1", "%' OR 1=1 --", "NEAR(file0 file1)", "file0 AND file1",
            "* OR *", "file0 OR \"", "\"\"", "\"\"\"", "a\0b", "\\", "'", "\"", "%", "_", "ab OR cd", "-file0", "file0*", "^file", "col:file0", "{name}: file0",
        })
        {
            var q = new AndNode([new PredicateNode(new NamePredicate(text))]);
            var ids = await SearchTestKit.Collect(engine, new SearchRequest(q, LibraryView.All, SortOrder.Default), Ct);
            Assert.True(ids.Count <= 4, text);   // single-character texts may match several; none may throw
            Assert.Equal(4, Rows());
        }

        // Only literal "contains" semantics: FTS operator words match nothing.
        Assert.Empty(await SearchTestKit.Collect(engine, new SearchRequest(new AndNode([new PredicateNode(new NamePredicate("file0 AND file1"))]), LibraryView.All, SortOrder.Default), Ct));
        Assert.Empty(await SearchTestKit.Collect(engine, new SearchRequest(new AndNode([new PredicateNode(new NamePredicate("file0 OR file1"))]), LibraryView.All, SortOrder.Default), Ct));
        Assert.Empty(await SearchTestKit.Collect(engine, new SearchRequest(new AndNode([new PredicateNode(new NamePredicate("x' OR '1'='1"))]), LibraryView.All, SortOrder.Default), Ct));

        // Format and hash predicates bind their values too.
        Assert.Empty(await SearchTestKit.Collect(engine, new SearchRequest(new AndNode([new PredicateNode(new TypePredicate(TypeFilter.Format, "png' OR '1'='1"))]), LibraryView.All, SortOrder.Default), Ct));
        Assert.Equal(4, Rows());
        using var check = s.Db.OpenReader();
        Assert.Equal(1L, (long)check.Cmd("SELECT count(*) FROM sqlite_master WHERE name = 'files'").RunScalar()!);
    }
}
