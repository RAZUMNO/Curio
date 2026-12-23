using Curio.Core.Search;
using Curio.Core.Tags;

namespace Curio.Core.Tests;

public class QueryRewriterTests
{
    private static readonly SearchVocabulary Before =
        new(new HashSet<string>(StringComparer.Ordinal) { "artist", "character", "series", "meta", "studio" });

    private static string Rename(string text, string from, string to, params string[] stillUsed) =>
        QueryRewriter.Tags(text, Before, new Dictionary<TagRef, TagRef> { [Tag(from)] = Tag(to) }, stillUsed.Contains);

    // "group/name"; "name" is a general tag. A colon stays part of the name.
    private static TagRef Tag(string written) =>
        written.IndexOf('/') is var slash and >= 0 ? new TagRef(written[..slash], written[(slash + 1)..]) : new TagRef("", written);

    [Theory]
    [InlineData("cat", "cat", "dog", "dog")]
    [InlineData("-cat", "cat", "dog", "-dog")]
    [InlineData("  cat   inbox  ", "cat", "dog", "  dog   inbox  ")]
    [InlineData("CAT", "cat", "dog", "dog")]
    [InlineData("\"cat\"", "cat", "dog", "dog")]
    [InlineData("tag:cat", "cat", "dog", "dog")]
    [InlineData("cat cat -cat", "cat", "dog", "dog dog -dog")]
    [InlineData("(cat|bird)", "cat", "dog", "(dog|bird)")]
    [InlineData("-(a (cat|b) | cat) z", "cat", "dog", "-(a (dog|b) | dog) z")]
    [InlineData("( cat )", "cat", "dog", "( dog )")]
    [InlineData("artist:wlop", "artist/wlop", "artist/w_lop", "artist:w_lop")]
    [InlineData("Artist:WLOP width:>5", "artist/wlop", "character/wlop", "character:wlop width:>5")]
    [InlineData("tag:artist:wlop", "artist/wlop", "artist/x", "artist:x")]
    [InlineData("artist:wlop", "artist/wlop", "wlop2", "wlop2")]
    [InlineData("wlop", "artist/wlop", "artist/x", "x")]
    [InlineData("wlop", "artist/wlop", "character/wlop", "wlop")]
    [InlineData("artist:wlop", "series/wlop", "series/x", "artist:wlop")]
    [InlineData("character:cat", "cat", "dog", "character:cat")]
    [InlineData("cat", "cat", "inbox", "tag:\"inbox\"")]
    [InlineData("cat", "cat", "a|b", "tag:\"a|b\"")]
    [InlineData("(cat)", "cat", "x)", "(tag:\"x)\")")]
    [InlineData("-cat", "cat", "___", "-tag:\"___\"")]
    [InlineData("cat", "cat", "-_-", "tag:\"-_-\"")]
    [InlineData("artist:wlop", "artist/wlop", "artist/a\"b", "tag:\"artist:a\\\"b\"")]
    [InlineData("re:zero", "re:zero", "zero", "zero")]
    [InlineData("studio:x", "studio/x", "studio/y", "studio:y")]
    // A general name that would read as a group's prefix cannot be written; in a group it can.
    [InlineData("cat", "cat", "studio:x", "cat")]
    [InlineData("cat", "cat", "artist/studio:x", "artist:studio:x")]
    [InlineData("artist:wlop", "artist/wlop", "studio:x", "artist:wlop")]
    [InlineData("cat (dog", "cat", "dog", "dog (dog")]
    [InlineData("width:abc cat", "cat", "dog", "width:abc dog")]
    public void Renames(string text, string from, string to, string expected) =>
        Assert.Equal(expected, Rename(text, from, to));

    [Fact]
    public void Bare_name_still_used_keeps_both()
    {
        Assert.Equal("(cat|dog)", Rename("cat", "artist/cat", "artist/dog", "cat"));
        Assert.Equal("-(cat|dog) x", Rename("-cat x", "cat", "dog", "cat"));
        Assert.Equal("((cat|dog)|y)", Rename("(cat|y)", "cat", "dog", "cat"));
        // A term with a group means that tag only.
        Assert.Equal("artist:dog", Rename("artist:cat", "artist/cat", "artist/dog", "cat"));
    }

    [Fact]
    public void A_bare_name_of_several_renamed_tags_lists_each_new_name_once()
    {
        var renamed = new Dictionary<TagRef, TagRef>
        {
            [new("", "cat")] = new("", "tiger"),
            [new("artist", "cat")] = new("artist", "lion"),
            [new("series", "cat")] = new("meta", "tiger"),
        };
        Assert.Equal("(lion|tiger)", QueryRewriter.Tags("cat", Before, renamed, _ => false));
        Assert.Equal("(cat|lion|tiger)", QueryRewriter.Tags("cat", Before, renamed, _ => true));

        // One of them keeps the name: it is listed once, whether or not others have it too.
        renamed[new("series", "cat")] = new("meta", "cat");
        Assert.Equal("(cat|lion|tiger)", QueryRewriter.Tags("cat", Before, renamed, _ => true));
        Assert.Equal("(cat|lion|tiger)", QueryRewriter.Tags("cat", Before, renamed, _ => false));
    }

    [Theory]
    [InlineData("cat", "cat", "artist/dog", "artist:dog")]
    [InlineData("-cat", "cat", "artist/dog", "-artist:dog")]
    [InlineData("cat", "cat", "dog", "dog")]                        // a general tag has no exact form
    [InlineData("cat", "cat", "artist/cat", "cat")]                 // the name is the same: nothing to write
    public void A_new_name_that_another_tag_has_is_written_with_its_group(string text, string from, string to, string expected) =>
        Assert.Equal(expected, QueryRewriter.Tags(text, Before, new Dictionary<TagRef, TagRef> { [Tag(from)] = Tag(to) }, _ => false, _ => true));

    [Fact]
    public void The_old_name_stays_bare_beside_a_new_name_with_its_group()
    {
        var renamed = new Dictionary<TagRef, TagRef> { [new("", "cat")] = new("artist", "dog") };
        Assert.Equal("(cat|artist:dog)", QueryRewriter.Tags("cat", Before, renamed, _ => true, _ => true));
        Assert.Equal("dog", QueryRewriter.Tags("cat", Before, renamed, _ => false, _ => false));
    }

    [Theory]
    [InlineData("")]
    [InlineData("artist:w* wl* *op -artist:*")]
    [InlineData("name:wlop type:png folder:wlop rating:e tags:>1")]
    [InlineData("\"wlop")]
    [InlineData("url:wlop (")]
    public void Patterns_and_other_text_stay(string text) => Assert.Same(text, Rename(text, "artist/wlop", "artist/x"));

    [Fact]
    public void Nothing_to_change_gives_the_same_instance()
    {
        const string text = "artist:wlop CAT folder:a";
        Assert.Same(text, Rename(text, "dog", "cow"));
        Assert.Same(text, Rename(text, "artist/wlop", "artist/wlop"));
        Assert.Same(text, QueryRewriter.Folder(text, Before, ["b"], ["c"]));
        Assert.Same(text, QueryRewriter.Folder(text, Before, ["a"], ["a"]));
    }

    [Theory]
    [InlineData("folder:Art", "Art", "Pictures", "folder:Pictures")]
    [InlineData("folder:art/Sketches/x", "Art", "Pictures", "folder:Pictures/Sketches/x")]
    [InlineData("-folder:/Art/ inbox", "Art", "Pictures", "-folder:Pictures inbox")]
    [InlineData("(folder:Art|folder:Arts)", "Art", "New Art", "(folder:\"New Art\"|folder:Arts)")]
    [InlineData("folder:Art/a folder:Art/b", "Art/a", "c", "folder:c folder:Art/b")]
    [InlineData("folder:Art/a", "Art/a", "Old/Art/a", "folder:Old/Art/a")]
    [InlineData("folder:x/Art", "Art", "Pictures", "folder:x/Art")]
    [InlineData("folder:Art", "Art/a", "b", "folder:Art")]
    [InlineData("folder:none", "none", "x", "folder:none")]
    [InlineData("folder:/none", "none", "x", "folder:x")]
    [InlineData("folder:x", "x", "none", "folder:/none")]
    [InlineData("folder:fate Art tag:folder:Art", "Fate", "FATE", "folder:FATE Art tag:folder:Art")]
    public void Folder_paths(string text, string from, string to, string expected) =>
        Assert.Equal(expected, QueryRewriter.Folder(text, Before, from.Split('/'), to.Split('/')));

    [Fact]
    public void Too_long_stays()
    {
        var long1 = new string('b', 200);
        var longText = string.Join(' ', Enumerable.Repeat("a", 30));
        Assert.Same(longText, Rename(longText, "a", long1));                       // too many characters

        var manyTerms = string.Join(' ', Enumerable.Repeat("a", SearchParser.MaxTerms));
        Assert.Same(manyTerms, Rename(manyTerms, "a", "b", "a"));                   // too many terms

        var deep = new string('(', SearchParser.MaxDepth) + "a" + new string(')', SearchParser.MaxDepth);
        Assert.Same(deep, Rename(deep, "a", "b", "a"));                             // too deep
        Assert.Same(longText, QueryRewriter.Folder(longText, Before, ["a"], ["b"]));
        var folders = string.Join(' ', Enumerable.Repeat("folder:a", 30));
        Assert.Same(folders, QueryRewriter.Folder(folders, Before, ["a"], [long1]));
    }

    // ---- random round trips ----

    private static readonly TagRef[] Tags =
    [
        new("", "cat"), new("artist", "cat"), new("artist", "wlop"), new("series", "fate"), new("", "blue_eyes"),
        new("", "-x"), new("", "a(b"), new("", "re:zero"), new("studio", "q"), new("", "inbox"), new("", "a|b"),
    ];

    private static readonly TagRef[] NewTags =
    [
        new("", "dog"), new("artist", "dog"), new("character", "cat"), new("", "cat"), new("", "type:x"), new("artist", "a_b"),
        new("", "x)"), new("", "___"), new("series", "-z"), new("studio", "p\"q"), new("", ":)"), new("meta", "(m"),
    ];

    private static readonly string[][] Paths =
        [["Art"], ["Art", "Sketches"], ["art", "x y"], ["none"], ["Other", "Art"], ["a(b", "c|d"], ["-e", "<f"]];

    [Fact]
    public void Random_texts_round_trip()
    {
        var after = new SearchVocabulary(Before.Groups);
        var random = new Random(36);
        var changed = 0;
        for (var round = 0; round < 2_000; round++)
        {
            var renamed = new Dictionary<TagRef, TagRef>();
            for (var i = random.Next(1, 5); i > 0; i--) renamed[Pick(Tags)] = Pick(NewTags);
            var used = Tags.Where(_ => random.Next(3) == 0).Select(t => t.Name).ToHashSet();
            var (from, to) = (Pick(Paths), Pick(Paths));
            var text = Text(random, 0);
            var old = SearchParser.Parse(text, DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc, Before).Query;
            Assert.True(old is not null, text);

            var tagged = QueryRewriter.Tags(text, Before, renamed, used.Contains);
            var moved = QueryRewriter.Folder(tagged, after, from, to);

            var expected = Replace(old, p => ExpectedFolder(ExpectedTag(p, renamed, used), from, to));
            var actual = SearchParser.Parse(moved, DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc, after).Query;
            Assert.True(expected.Equals(actual), $"{text}\n  became {moved}");
            if (moved != text) changed++;
        }

        Assert.True(changed > 500, $"only {changed} texts changed");

        T Pick<T>(T[] from) => from[random.Next(from.Length)];
    }

    private static string Text(Random random, int depth)
    {
        var terms = Enumerable.Range(0, random.Next(1, depth == 0 ? 6 : 3)).Select(_ =>
        {
            var minus = random.Next(4) == 0 ? "-" : "";
            var tag = Tags[random.Next(Tags.Length)];
            return minus + random.Next(depth < 3 ? 10 : 8) switch
            {
                0 or 1 or 2 => SearchText.QuoteTag(tag),
                3 => SearchText.QuoteTag(new TagRef("", tag.Name)),
                4 => SearchText.QuoteFolder(Paths[random.Next(Paths.Length)]),
                5 => "artist:w*",
                6 => "folder:none",
                7 => "type:png",
                _ => random.Next(2) == 0
                    ? $"({Text(random, depth + 1)})"
                    : $"( {Text(random, depth + 1)} | {Text(random, depth + 1)} )",
            };
        });
        return string.Join(random.Next(2) == 0 ? " " : "  ", terms);
    }

    private static SearchNode Replace(SearchNode node, Func<Predicate, SearchNode> leaf) => node switch
    {
        AndNode and => new AndNode([.. and.Terms.Select(t => Replace(t, leaf))]),
        OrNode or => new OrNode([.. or.Terms.Select(t => Replace(t, leaf))]),
        NotNode not => new NotNode(Replace(not.Term, leaf)),
        PredicateNode p => leaf(p.Predicate),
        _ => throw new InvalidOperationException(),
    };

    private static Predicate ExpectedFolder(Predicate predicate, string[] from, string[] to) =>
        predicate is FolderPredicate { Path: { } path } && path.Count >= from.Length && !from.SequenceEqual(to)
        && new FolderPredicate([.. path.Take(from.Length)]).Equals(new FolderPredicate(from))
            ? new FolderPredicate([.. to, .. path.Skip(from.Length)])
            : predicate;

    private static SearchNode ExpectedFolder(SearchNode node, string[] from, string[] to) =>
        Replace(node, p => new PredicateNode(ExpectedFolder(p, from, to)));

    private static SearchNode ExpectedTag(Predicate predicate, Dictionary<TagRef, TagRef> renamed, HashSet<string> used)
    {
        static SearchNode Leaf(string? group, string name) => new PredicateNode(new TagPredicate(group, name));
        if (predicate is not TagPredicate tag) return new PredicateNode(predicate);
        if (tag.Group is { } group)
        {
            return renamed.TryGetValue(new TagRef(group, tag.Name), out var to)
                ? Leaf(to.Group.Length == 0 ? null : to.Group, to.Name)
                : new PredicateNode(predicate);
        }

        var names = renamed.Where(r => r.Key.Name == tag.Name).Select(r => r.Value.Name).Distinct().Order(StringComparer.Ordinal).ToList();
        if (names.Count == 0) return new PredicateNode(predicate);
        if (names.Remove(tag.Name) || (names.Count > 0 && used.Contains(tag.Name))) names.Insert(0, tag.Name);
        return names.Count == 1 ? Leaf(null, names[0]) : new OrNode([.. names.Select(n => Leaf(null, n))]);
    }
}
