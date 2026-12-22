using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Data.Library;
using Curio.Data.Search;
using Curio.Data.Sql;
using Curio.Data.Tags;

namespace Curio.Data.Tests;

/// <summary>Search by tag against a naive evaluation of the same query over a random library with rules.</summary>
public class TagSearchRandomTests
{
    private const int Files = 1_500;
    private const int Queries = 500;
    private const string Md5Of7 = "07070707070707070707070707070707";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Words = ["red", "blue", "eyes", "hair", "sky", "cat"];
    private static readonly string[] Groups = ["", "artist", "character"];

    private sealed record Tag(long Id, string Group, string Name);

    private sealed record Row(long Id, SeedFile File, string Name, long? Rating)
    {
        public HashSet<long> Given { get; } = [];
        public HashSet<long> Shown { get; } = [];
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Random_queries_with_every_M1_predicate_equal_a_naive_search(int seed)
    {
        var random = new Random(seed);
        using var tmp = new TempDir();
        await using var session = await SearchTestKit.NewLibrary(tmp);
        var db = session.Db;

        // Tags, some names in more than one group, and rules that cannot loop: a tag only points at a later one.
        var tags = new List<Tag>();
        for (var i = 0; i < 40; i++)
        {
            var group = Groups[random.Next(Groups.Length)];
            var name = Words[random.Next(Words.Length)] + "_" + Words[random.Next(Words.Length)];
            if (tags.Any(t => t.Group == group && t.Name == name)) continue;
            tags.Add(new Tag(TagSeed.Tag(db, name, group), group, name));
        }

        var synonyms = new Dictionary<long, long>();
        var parents = new List<(long Child, long Parent)>();
        for (var i = 0; i < tags.Count - 1; i++)
        {
            var later = tags[random.Next(i + 1, tags.Count)].Id;
            if (random.Next(6) == 0)
            {
                synonyms[tags[i].Id] = later;
                TagSeed.Synonym(db, tags[i].Id, later);
            }
            else if (random.Next(3) == 0)
            {
                parents.Add((tags[i].Id, later));
                TagSeed.Parent(db, tags[i].Id, later);
            }
        }

        var seeds = new List<SeedFile>();
        var names = new List<string>();
        var ids = SearchSeed.InsertMany(db, Files, (f, i) =>
        {
            f.Status = random.Next(10) switch { < 5 => "inbox", < 8 => "archived", _ => "trashed" };
            f.ImportedAt = 1_800_000_000_000 + random.Next(300);
            f.Size = random.Next(1, 20) * 1_000L;
            f.Width = random.Next(8) == 0 ? null : random.Next(10, 20);
            f.Height = random.Next(8) == 0 ? null : random.Next(10, 20);
            f.DurationMs = random.Next(3) == 0 ? null : random.Next(5) * 1_000L;
            if (random.Next(4) == 0) (f.Mime, f.Ext) = ("video/mp4", "mp4");
            if (i == 7) f.Md5 = Convert.FromHexString(Md5Of7);
            names.Add(random.Next(5) == 0 ? "holiday" : "scan");
            f.Names.Add(names[^1] + i + ".png");
            seeds.Add(f);
        });

        var rows = new List<Row>();
        await db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd("UPDATE files SET rating = $r WHERE id = $id", tx).P("$r", 0).P("$id", 0);
            for (var i = 0; i < ids.Count; i++)
            {
                long? rating = random.Next(3) == 0 ? random.Next(4) : null;
                rows.Add(new Row(ids[i], seeds[i], names[i], rating));
                cmd.Parameters["$r"].Value = (object?)rating ?? DBNull.Value;
                cmd.Parameters["$id"].Value = ids[i];
                cmd.ExecuteNonQuery();
            }

            return 0;
        }, Ct);

        for (var i = 0; i < tags.Count; i++)
        {
            var share = i % 7 == 0 ? 2 : random.Next(5, 80);   // a few very common ones
            long[] given = [.. rows.Where(_ => random.Next(share) == 0).Select(r => r.Id)];
            TagSeed.Give(db, tags[i].Id, given);
            foreach (var row in rows.Where(r => given.Contains(r.Id))) row.Given.Add(tags[i].Id);
        }

        // What a file shows, worked out here from the rules alone.
        long Resolve(long t)
        {
            while (synonyms.TryGetValue(t, out var next)) t = next;
            return t;
        }

        var up = parents.ToLookup(p => Resolve(p.Child), p => Resolve(p.Parent));
        void Show(HashSet<long> shown, long t)
        {
            if (!shown.Add(t)) return;
            foreach (var parent in up[t]) Show(shown, parent);
        }

        foreach (var row in rows)
            foreach (var tag in row.Given) Show(row.Shown, Resolve(tag));

        bool Matches(SearchNode node, Row f) => node switch
        {
            AndNode and => and.Terms.All(t => Matches(t, f)),
            OrNode or => or.Terms.Any(t => Matches(t, f)),
            NotNode not => !Matches(not.Term, f),
            PredicateNode { Predicate: var p } => p switch
            {
                TagPredicate t => tags.Any(x => x.Name == t.Name && (t.Group is null || x.Group == t.Group) && f.Shown.Contains(Resolve(x.Id))),
                TagPatternPredicate t => tags.Any(x => (t.Group is null || x.Group == t.Group) && Fits(x.Name, t.Parts) && f.Shown.Contains(Resolve(x.Id))),
                TagCountPredicate t => Compare(f.Given.Count, t.Op, t.Value),
                RatingPredicate t => f.Rating == (t.Rating is { } r ? (long)r : null),
                TypePredicate => f.File.Mime.StartsWith("video/", StringComparison.Ordinal),
                ComparePredicate { Field: CompareField.Width } t => f.File.Width is { } w && Compare(w, t.Op, t.Value),
                ComparePredicate { Field: CompareField.Height } t => f.File.Height is { } h && Compare(h, t.Op, t.Value),
                ComparePredicate { Field: CompareField.DurationMs } t => f.File.DurationMs is { } d && Compare(d, t.Op, t.Value),
                ComparePredicate t => Compare(f.File.Size, t.Op, t.Value),
                NamePredicate => f.Name == "holiday",
                HashPredicate => Convert.ToHexStringLower(f.File.Md5) == Md5Of7,
                StatusPredicate => f.File.Status == "inbox",
                ImportedPredicate t => f.File.ImportedAt >= t.FromMs && f.File.ImportedAt < t.ToMs,
                _ => throw new InvalidOperationException(p.ToString()),
            },
            _ => throw new InvalidOperationException(node.ToString()),
        };

        Predicate Leaf()
        {
            var tag = tags[random.Next(tags.Count)];
            var group = random.Next(3) == 0 ? tag.Group : null;
            if (group?.Length == 0) group = null;
            var op = (CompareOp)random.Next(5);
            return random.Next(22) switch
            {
                < 7 => new TagPredicate(group, tag.Name),
                7 => new TagPredicate(null, "no_such_tag"),
                8 => new TagPatternPredicate(group, [tag.Name[..(tag.Name.IndexOf('_') + 1)], ""]),
                9 => new TagPatternPredicate(group, ["", Words[random.Next(Words.Length)]]),
                10 => new TagCountPredicate(op, random.Next(6)),
                11 => new RatingPredicate(random.Next(3) == 0 ? null : (FileRating)random.Next(4)),
                12 => new TypePredicate(TypeFilter.Video, null),
                13 => new ComparePredicate(CompareField.Width, op, random.Next(10, 20), 1),
                14 => new ComparePredicate(CompareField.SizeBytes, op, random.Next(1, 20) * 1_000L, 1),
                15 => new NamePredicate("holiday"),
                16 => random.Next(3) == 0 ? new HashPredicate(HashAlgoFilter.Md5, Convert.FromHexString(Md5Of7)) : new TagPredicate(group, tag.Name),
                17 => new StatusPredicate(FileStatusFilter.Inbox),
                19 => new ComparePredicate(CompareField.Height, op, random.Next(10, 20), 1),
                20 => new ComparePredicate(CompareField.DurationMs, op, random.Next(5) * 1_000L, 1),
                18 => new ImportedPredicate(1_800_000_000_000 + random.Next(150), 1_800_000_000_000 + 150 + random.Next(150)),
                _ => new TagPredicate(group, tag.Name),
            };
        }

        SearchNode Node(int depth) => random.Next(depth >= 3 ? 1 : 6) switch
        {
            0 or 1 => new PredicateNode(Leaf()),
            2 => new NotNode(Node(depth + 1)),
            3 => new OrNode([.. Enumerable.Range(0, random.Next(2, 4)).Select(_ => Node(depth + 1))]),
            _ => new AndNode([.. Enumerable.Range(0, random.Next(2, 4)).Select(_ => Node(depth + 1))]),
        };

        var index = new TagIndex(db);
        await TagService.OpenAsync(db, index, new FakeClock(1));
        var engine = new SearchEngine(db, index);
        var longer = 0;
        for (var n = 0; n < Queries; n++)
        {
            var query = Node(0);
            var view = (LibraryView)random.Next(3);
            var sort = new SortOrder((SortKey)random.Next(4), random.Next(2) == 0);
            (engine.ListUpTo, engine.GiveUpUpTo, engine.GiveUpAfter) = random.Next(4) switch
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
                } && Matches(query, f))
                .Select(f => (Key: sort.Key switch
                {
                    SortKey.Imported => f.File.ImportedAt,
                    SortKey.Size => f.File.Size,
                    SortKey.Resolution => f.File.Width * f.File.Height ?? -1,
                    _ => f.File.DurationMs ?? -1,
                }, f.Id))
                .OrderBy(x => x).Select(x => x.Id).ToList();
            if (sort.Descending) expected.Reverse();

            var chunks = new List<long[]>();
            await foreach (var chunk in engine.StreamIdsAsync(new SearchRequest(query, view, sort), Ct)) chunks.Add(chunk);

            var what = $"seed {seed}, query {n}, {view} {sort}, lists up to {engine.ListUpTo}, after {engine.GiveUpAfter}: {Text(query)}";
            Assert.True(expected.SequenceEqual(chunks.SelectMany(c => c)), $"{what}\nexpected {expected.Count}, got {chunks.Sum(c => c.Length)}");
            Assert.Equal(Math.Min(expected.Count, SearchEngine.FirstChunk), chunks.Count == 0 ? 0 : chunks[0].Length);
            Assert.Equal(expected.Count == 0 ? 0 : expected.Count <= SearchEngine.FirstChunk ? 1 : 2, chunks.Count);
            if (chunks.Count > 1) longer++;
        }

        Assert.True(longer > 30, $"only {longer} queries went past the first chunk");
    }

    private static bool Compare(long value, CompareOp op, long with) => op switch
    {
        CompareOp.Eq => value == with,
        CompareOp.Lt => value < with,
        CompareOp.Gt => value > with,
        CompareOp.Le => value <= with,
        _ => value >= with,
    };

    // The parts in order, the first at the start and the last at the end: what stars between them allow.
    private static bool Fits(string name, IReadOnlyList<string> parts)
    {
        var pattern = "^" + string.Join(".*", parts.Select(System.Text.RegularExpressions.Regex.Escape)) + "$";
        return System.Text.RegularExpressions.Regex.IsMatch(name, pattern);
    }

    private static string Text(SearchNode node) => node switch
    {
        AndNode and => "(" + string.Join(" ", and.Terms.Select(Text)) + ")",
        OrNode or => "(" + string.Join(" | ", or.Terms.Select(Text)) + ")",
        NotNode not => "-" + Text(not.Term),
        PredicateNode { Predicate: TagPatternPredicate p } => $"{p.Group}:{string.Join("*", p.Parts)}",
        PredicateNode p => p.Predicate.ToString()!,
        _ => node.ToString()!,
    };
}
