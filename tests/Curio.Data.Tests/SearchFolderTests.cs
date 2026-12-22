using Curio.Core.Folders;
using Curio.Core.Search;
using Curio.Data.Folders;
using Curio.Data.Library;
using Curio.Data.Search;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Microsoft.Data.Sqlite;
using SortKey = Curio.Core.Search.SortKey;

namespace Curio.Data.Tests;

public class SearchFolderTests : IAsyncLifetime
{
    private TempDir _tmp = null!;
    private LibrarySession _session = null!;
    private TagIndex _index = null!;
    private SearchEngine _engine = null!;
    private FolderService? _folders;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SqliteDatabase Db => _session.Db;

    public async ValueTask InitializeAsync()
    {
        _tmp = new TempDir();
        _session = await SearchTestKit.NewLibrary(_tmp);
        _index = new TagIndex(Db);
        _engine = new SearchEngine(Db, _index);
    }

    public async ValueTask DisposeAsync()
    {
        if (_folders is not null) await _folders.DisposeAsync();
        await _session.DisposeAsync();
        _tmp.Dispose();
    }

    // Reads the folders into the index, as the host does.
    private async Task<FolderService> Open() => _folders = await FolderService.OpenAsync(Db, _index, new FakeClock(5_000));

    private long File(Action<SeedFile>? edit = null) => SearchSeed.Insert(Db, edit);

    private long[] Files(int count) => [.. SearchSeed.InsertMany(Db, count, (_, _) => { })];

    private Task<List<long>> Find(string query, FolderScope? scope = null, LibraryView view = LibraryView.All, SortOrder? sort = null) =>
        SearchTestKit.Collect(_engine, new SearchRequest(SearchTestKit.Parse(query), view, sort ?? SortOrder.Default, scope), Ct);

    private async Task AssertFinds(string query, FolderScope? scope, params long[] files) =>
        Assert.Equal(files.Order(), (await Find(query, scope)).Order());

    private static readonly SortOrder Mine = new(SortKey.FolderOrder, false);

    [Fact]
    public async Task Scope_narrows_every_query()
    {
        var top = FolderSeed.Folder(Db, "top");
        var sub = FolderSeed.Folder(Db, "sub", top);
        var deep = FolderSeed.Folder(Db, "deep", sub);
        var other = FolderSeed.Folder(Db, "other");
        long a = File(f => f.Width = 10), b = File(f => f.Width = 20), c = File(f => f.Width = 30), d = File(f => f.Width = 40);
        var trashed = File(f => (f.Width, f.Status) = (50, "trashed"));
        FolderSeed.Put(Db, top, a, trashed);
        FolderSeed.Put(Db, sub, b);
        FolderSeed.Put(Db, deep, c);
        FolderSeed.Put(Db, other, d);
        await Open();

        await AssertFinds("", new FolderScope(top, false), a);
        await AssertFinds("", new FolderScope(top, true), a, b, c);
        await AssertFinds("width:>10", new FolderScope(top, true), b, c);
        await AssertFinds("(width:>10 | width:<15)", new FolderScope(sub, true), b, c);
        await AssertFinds("folder:other", new FolderScope(top, true));
        await AssertFinds("-folder:top/sub", new FolderScope(top, true), a);
        await AssertFinds("folder:none", new FolderScope(top, true));
        Assert.Equal([trashed], await Find("", new FolderScope(top, true), LibraryView.Trash));
        await AssertFinds("", new FolderScope(999_999, true));
        await AssertFinds("", new FolderScope(999_999, false));
        Assert.Empty(await Find("width:>0", new FolderScope(999_999, false), sort: Mine));
    }

    [Fact]
    public async Task Unknown_folder_matches_nothing()
    {
        var folder = FolderSeed.Folder(Db, "Fate");
        long a = File(), b = File();
        FolderSeed.Put(Db, folder, a);
        await Open();

        await AssertFinds("folder:fate", null, a);
        await AssertFinds("folder:Fate/Saber", null);
        await AssertFinds("folder:nothing", null);
        await AssertFinds("-folder:nothing", null, a, b);
        await AssertFinds("folder:none", null, b);
    }

    [Fact]
    public async Task Many_folders_are_one_set()
    {
        var top = FolderSeed.Folder(Db, "top");
        var subs = Enumerable.Range(0, 250).Select(i => FolderSeed.Folder(Db, "f" + i, top)).ToList();
        var files = Files(260);
        for (var i = 0; i < subs.Count; i++) FolderSeed.Put(Db, subs[i], files[i]);
        var few = FolderSeed.Folder(Db, "few");
        var child = FolderSeed.Folder(Db, "child", few);
        FolderSeed.Put(Db, child, files[255]);
        var folders = await Open();

        await AssertFinds("folder:top", null, files[..250]);
        Assert.DoesNotContain(subs, id => _index.IsCached(new SetKey.Folder(id)));
        await AssertFinds("folder:few", null, files[255]);
        Assert.True(_index.IsCached(new SetKey.Folder(child)));

        // The one set is dropped by a change of any folder.
        await folders.AddFilesAsync(subs[3], [files[259]], null, Ct);
        await AssertFinds("folder:top", null, [.. files[..250], files[259]]);
    }

    [Fact]
    public async Task Folder_none_sees_new_imports()
    {
        var folder = FolderSeed.Folder(Db, "a");
        var first = File();
        FolderSeed.Put(Db, folder, first);
        var second = File();
        await Open();
        await AssertFinds("folder:none", null, second);

        var later = File();   // nobody tells the index

        await AssertFinds("folder:none", null, second, later);
    }

    [Fact]
    public async Task My_order_needs_one_folder()
    {
        var folder = FolderSeed.Folder(Db, "a");
        await Open();

        await Assert.ThrowsAsync<ArgumentException>(() => Find("", null, sort: Mine));
        await Assert.ThrowsAsync<ArgumentException>(() => Find("", new FolderScope(folder, true), sort: Mine));
    }

    // Three files to a place: the file id breaks the tie.
    private long[] Ordered(long folder, int count)
    {
        var random = new Random(6);
        var files = SearchSeed.InsertMany(Db, count, (f, i) =>
        {
            f.Status = (i % 5) switch { 0 => "trashed", 1 => "archived", _ => "inbox" };
            f.Width = i % 4 == 0 ? 10 : 100;
        });
        var places = Enumerable.Range(0, count).Select(i => (long)(i / 3 + 1) * 1024).ToArray();
        random.Shuffle(places);
        Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd("INSERT INTO folder_files(folder_id, file_id, position, added_at) VALUES ($folder, $file, $position, 0)", tx)
                .P("$folder", folder).P("$file", 0L).P("$position", 0L);
            for (var i = 0; i < count; i++)
            {
                (cmd.Parameters["$file"].Value, cmd.Parameters["$position"].Value) = (files[i], places[i]);
                cmd.ExecuteNonQuery();
            }

            return 0;
        }, Ct).GetAwaiter().GetResult();
        return [.. files];
    }

    private List<long> Sorted(string where)
    {
        using var c = Db.OpenReader();
        using var cmd = c.Cmd($"SELECT file_id FROM folder_files ff JOIN files ON files.id = ff.file_id WHERE {where} ORDER BY ff.position, ff.file_id");
        using var r = cmd.ExecuteReader();
        var ids = new List<long>();
        while (r.Read()) ids.Add(r.GetInt64(0));
        return ids;
    }

    [Fact]
    public async Task My_order_streams_in_order()
    {
        var folder = FolderSeed.Folder(Db, "a");
        var other = FolderSeed.Folder(Db, "b");
        var files = Ordered(folder, 60_000);
        FolderSeed.Put(Db, other, files[..100]);
        await Open();
        var scope = new FolderScope(folder, false);

        var expected = Sorted($"folder_id = {folder} AND status <> 'trashed' AND width > 50");
        Assert.True(expected.Count > 33_280, "the case must cross two chunk boundaries");

        var chunks = new List<long[]>();
        var request = new SearchRequest(SearchTestKit.Parse("width:>50"), LibraryView.All, Mine, scope);
        await foreach (var chunk in _engine.StreamIdsAsync(request, Ct)) chunks.Add(chunk);

        Assert.Equal([SearchEngine.FirstChunk, SearchEngine.Chunk, expected.Count - SearchEngine.FirstChunk - SearchEngine.Chunk],
            chunks.Select(c => c.Length));
        Assert.Equal(expected, chunks.SelectMany(c => c));

        // Always ascending, and the folder's order with no query at all.
        Assert.Equal(Sorted($"folder_id = {folder} AND status = 'inbox'"),
            await Find("", scope, LibraryView.Inbox, new SortOrder(SortKey.FolderOrder, true)));
    }

    [Fact]
    public async Task My_order_stays_unique_while_reordered()
    {
        var folder = FolderSeed.Folder(Db, "a");
        var files = Files(1_500);
        FolderSeed.Put(Db, folder, files);
        await Open();

        var seen = new List<long>();
        var chunks = 0;
        await foreach (var chunk in _engine.StreamIdsAsync(new SearchRequest(null, LibraryView.All, Mine, new FolderScope(folder, false)), Ct))
        {
            seen.AddRange(chunk);
            if (chunks++ == 0)
            {
                // The first file, already shown, goes to the end before the rest is read.
                await Db.Writer.RunAsync((c, tx) =>
                {
                    using var cmd = c.Cmd("UPDATE folder_files SET position = 99999999 WHERE file_id = $file", tx).P("$file", files[0]);
                    return cmd.ExecuteNonQuery();
                }, Ct);
            }
        }

        Assert.Equal(files, seen);
    }

    [Theory]
    [InlineData("")]
    [InlineData("width:>1")]
    [InlineData("name:holiday")]
    [InlineData("md5:0102030405060708090a0b0c0d0e0f10")]
    [InlineData("folder:a -folder:none")]
    public async Task My_order_uses_its_index(string query)
    {
        var folder = FolderSeed.Folder(Db, "a");
        FolderSeed.Put(Db, folder, Files(100));
        await Open();
        var node = SearchTestKit.Parse(query);
        var plan = SetPlan.Needs(node) ? await SetPlan.BuildAsync(node!, _index, Db, Ct) : null;

        using var c = Db.OpenReader();
        using var inSet = new InSet(c, plan is null ? [] : [.. plan.Terms.Select(t => t.Set)]);
        foreach (var view in Enum.GetValues<LibraryView>())
        foreach (var seek in new[] { false, true })
        {
            var request = new SearchRequest(node, view, Mine, new FolderScope(folder, false));
            var (sql, parameters) = SearchEngine.BuildStatement(request, seek, plan);
            Assert.DoesNotContain("OFFSET", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(parameters, p => p.ParameterName == "$folder" && (long)p.Value! == folder);
            var lines = new List<string>();
            using (var cmd = c.Cmd("EXPLAIN QUERY PLAN " + sql))
            {
                foreach (var p in parameters) cmd.P(p.ParameterName, p.Value);
                cmd.P("$limit", 1);
                if (seek) cmd.P("$k", 0).P("$id", 0);
                using var r = cmd.ExecuteReader();
                while (r.Read()) lines.Add(r.GetString(3));
            }

            var text = $"{query} {view} {(seek ? "seek" : "first")}:\n{string.Join("\n", lines)}\n{sql}";
            var sought = seek ? @"folder_id=\? AND \(position,file_id\)>\(\?,\?\)" : @"folder_id=\?";
            Assert.True(lines.Any(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^SEARCH ff USING COVERING INDEX ix_folder_files_order \(" + sought + @"\)")), text);
            Assert.False(lines.Any(l => l.Contains("TEMP B-TREE", StringComparison.Ordinal)), text);
            Assert.True(lines.Any(l => l.StartsWith("SEARCH files USING INTEGER PRIMARY KEY (rowid=?)", StringComparison.Ordinal)), text);
        }
    }

    private const string Md5Of7 = "07070707070707070707070707070707";

    private sealed record Row(long Id, SeedFile File, string Name)
    {
        public Dictionary<long, long> Folders { get; } = [];   // folder → position
        public bool Tagged { get; set; }
    }

    private sealed record Folder(long Id, long? Parent, string Name);

    [Theory]
    [InlineData(34)]
    public async Task Folder_terms_match_a_model(int seed)
    {
        const int count = 1_500, queries = 400;
        var random = new Random(seed);
        string[] words = ["Fate", "saber", "2024", "My pictures"];

        // A forest up to four deep, with the same names in several places.
        var folders = new List<Folder>();
        for (var i = 0; i < 30; i++)
        {
            var parent = folders.Count > 0 && random.Next(3) > 0 ? folders[random.Next(folders.Count)] : null;
            var depth = 1;
            for (var p = parent; p is not null; p = folders.SingleOrDefault(f => f.Id == p.Parent)) depth++;
            var name = words[random.Next(words.Length)];
            if (depth > 4 || folders.Any(f => f.Parent == parent?.Id && f.Name == name)) continue;
            folders.Add(new Folder(FolderSeed.Folder(Db, name, parent?.Id), parent?.Id, name));
        }

        var tag = TagSeed.Tag(Db, "cat");
        var seeds = new List<(SeedFile File, string Name)>();
        var ids = SearchSeed.InsertMany(Db, count, (f, i) =>
        {
            f.Status = random.Next(10) switch { < 5 => "inbox", < 8 => "archived", _ => "trashed" };
            f.ImportedAt = 1_800_000_000_000 + random.Next(300);
            f.Size = random.Next(1, 20) * 1_000L;
            f.Width = random.Next(8) == 0 ? null : random.Next(10, 20);
            if (random.Next(4) == 0) (f.Mime, f.Ext) = ("video/mp4", "mp4");
            if (i == 7) f.Md5 = Convert.FromHexString(Md5Of7);
            var name = random.Next(5) == 0 ? "holiday" : "scan";
            f.Names.Add(name + i + ".png");
            seeds.Add((f, name));
        });
        var rows = ids.Select((id, i) => new Row(id, seeds[i].File, seeds[i].Name)).ToList();

        foreach (var (folder, n) in folders.Select((f, n) => (f, n)))
        {
            var share = n % 7 == 0 ? 2 : random.Next(5, 60);
            var members = rows.Where(_ => random.Next(share) == 0).OrderBy(_ => random.Next()).ToList();
            FolderSeed.Put(Db, folder.Id, [.. members.Select(r => r.Id)]);
            for (var i = 0; i < members.Count; i++) members[i].Folders[folder.Id] = (i + 1) * 1024L;
        }

        foreach (var row in rows.Where(_ => random.Next(3) == 0)) row.Tagged = true;
        TagSeed.Give(Db, tag, [.. rows.Where(r => r.Tagged).Select(r => r.Id)]);
        await TagService.OpenAsync(Db, _index, new FakeClock(1));
        await Open();

        List<string> PathOf(Folder f)
        {
            var path = f.Parent is { } p ? PathOf(folders.Single(x => x.Id == p)) : [];
            path.Add(f.Name);
            return path;
        }

        bool Inside(long folder, long ancestor) =>
            folder == ancestor || folders.Single(f => f.Id == folder).Parent is { } p && Inside(p, ancestor);

        bool InTree(Row row, long top, bool withSubfolders) =>
            row.Folders.Keys.Any(f => withSubfolders ? Inside(f, top) : f == top);

        bool Matches(SearchNode node, Row f) => node switch
        {
            AndNode and => and.Terms.All(t => Matches(t, f)),
            OrNode or => or.Terms.Any(t => Matches(t, f)),
            NotNode not => !Matches(not.Term, f),
            PredicateNode { Predicate: var p } => p switch
            {
                FolderPredicate { Path: null } => f.Folders.Count == 0,
                FolderPredicate t => folders.Where(x => PathOf(x).Select(FolderName.Key).SequenceEqual(t.Path!.Select(FolderName.Key)))
                    .Any(x => InTree(f, x.Id, true)),
                TagPredicate => f.Tagged,
                TypePredicate => f.File.Mime.StartsWith("video/", StringComparison.Ordinal),
                ComparePredicate { Field: CompareField.Width } t => f.File.Width is { } w && Compare(w, t.Op, t.Value),
                ComparePredicate t => Compare(f.File.Size, t.Op, t.Value),
                NamePredicate => f.Name == "holiday",
                HashPredicate => Convert.ToHexStringLower(f.File.Md5) == Md5Of7,
                StatusPredicate => f.File.Status == "inbox",
                _ => throw new InvalidOperationException(p.ToString()),
            },
            _ => throw new InvalidOperationException(node.ToString()),
        };

        Predicate Leaf()
        {
            var op = (CompareOp)random.Next(5);
            return random.Next(14) switch
            {
                < 4 => new FolderPredicate([.. PathOf(folders[random.Next(folders.Count)]).Select(n => random.Next(2) == 0 ? n.ToUpperInvariant() : n)]),
                4 => new FolderPredicate([words[random.Next(words.Length)], words[random.Next(words.Length)]]),
                5 => new FolderPredicate(["no such folder"]),
                6 => new FolderPredicate(null),
                7 => new TagPredicate(null, "cat"),
                8 => new TypePredicate(TypeFilter.Video, null),
                9 => new ComparePredicate(CompareField.Width, op, random.Next(10, 20), 1),
                10 => new ComparePredicate(CompareField.SizeBytes, op, random.Next(1, 20) * 1_000L, 1),
                11 => new NamePredicate("holiday"),
                12 => random.Next(3) == 0 ? new HashPredicate(HashAlgoFilter.Md5, Convert.FromHexString(Md5Of7)) : new FolderPredicate(null),
                _ => new StatusPredicate(FileStatusFilter.Inbox),
            };
        }

        SearchNode Node(int depth) => random.Next(depth >= 3 ? 1 : 6) switch
        {
            0 or 1 => new PredicateNode(Leaf()),
            2 => new NotNode(Node(depth + 1)),
            3 => new OrNode([.. Enumerable.Range(0, random.Next(2, 4)).Select(_ => Node(depth + 1))]),
            _ => new AndNode([.. Enumerable.Range(0, random.Next(2, 4)).Select(_ => Node(depth + 1))]),
        };

        int mine = 0, found = 0, longer = 0;
        for (var n = 0; n < queries; n++)
        {
            var query = random.Next(8) == 0 ? null : Node(0);
            var view = (LibraryView)random.Next(3);
            var scope = random.Next(3) == 0 ? null : new FolderScope(folders[random.Next(folders.Count)].Id, random.Next(2) == 0);
            var sort = scope is { WithSubfolders: false } && random.Next(2) == 0 ? Mine : new SortOrder((SortKey)random.Next(4), random.Next(2) == 0);
            (_engine.ListUpTo, _engine.GiveUpUpTo, _engine.GiveUpAfter) = random.Next(4) switch
            {
                0 => (5_000, 50_000, 60_000L),
                1 => (0, 50_000, 30L),
                2 => (0, 50_000, 700L),
                _ => (0, 0, 60_000L),
            };

            var expected = rows.Where(f => view switch
                {
                    LibraryView.Inbox => f.File.Status == "inbox",
                    LibraryView.All => f.File.Status != "trashed",
                    _ => f.File.Status == "trashed",
                }
                && (scope is null || InTree(f, scope.Folder, scope.WithSubfolders))
                && (query is null || Matches(query, f)))
                .Select(f => (Key: sort.Key switch
                {
                    SortKey.Imported => f.File.ImportedAt,
                    SortKey.Size => f.File.Size,
                    SortKey.Resolution => f.File.Width * f.File.Height ?? -1,
                    SortKey.Duration => f.File.DurationMs ?? -1,
                    _ => f.Folders[scope!.Folder],
                }, f.Id))
                .OrderBy(x => x).Select(x => x.Id).ToList();
            if (sort.Key != SortKey.FolderOrder && sort.Descending) expected.Reverse();

            var actual = await SearchTestKit.Collect(_engine, new SearchRequest(query, view, sort, scope), Ct);

            Assert.True(expected.SequenceEqual(actual),
                $"seed {seed}, query {n}, {view} {sort} {scope}: expected {expected.Count}, got {actual.Count}\n{Text(query)}");
            if (sort.Key == SortKey.FolderOrder) mine++;
            if (expected.Count > 0) found++;
            if (expected.Count > SearchEngine.FirstChunk) longer++;
        }

        Assert.True(mine > 30 && found > 150 && longer > 30, $"{mine} in my order, {found} with results, {longer} past the first chunk");
    }

    private static bool Compare(long value, CompareOp op, long with) => op switch
    {
        CompareOp.Eq => value == with,
        CompareOp.Lt => value < with,
        CompareOp.Gt => value > with,
        CompareOp.Le => value <= with,
        _ => value >= with,
    };

    private static string Text(SearchNode? node) => node switch
    {
        null => "",
        AndNode and => "(" + string.Join(" ", and.Terms.Select(Text)) + ")",
        OrNode or => "(" + string.Join(" | ", or.Terms.Select(Text)) + ")",
        NotNode not => "-" + Text(not.Term),
        PredicateNode { Predicate: FolderPredicate p } => "folder:" + (p.Path is null ? "none" : string.Join('/', p.Path)),
        PredicateNode p => p.Predicate.ToString()!,
        _ => node.ToString()!,
    };
}
