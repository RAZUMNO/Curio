using Curio.Core.Tags;

namespace Curio.Core.Tests;

public class TagGraphTests
{
    private const long Saber = 1, Fate = 2, TypeMoon = 3, Fgo = 4, GrandOrder = 5, Old = 6, Nasu = 7;

    private static TagGraph Graph(IEnumerable<(long, long)>? synonyms = null, IEnumerable<(long, long)>? parents = null) =>
        TagGraph.Build(synonyms ?? [], parents ?? []);

    [Fact]
    public void Synonyms_are_those_of_the_preferred_tag()
    {
        var graph = Graph(synonyms: [(Old, Fgo), (Fgo, GrandOrder)], parents: [(GrandOrder, Fate)]);

        foreach (var member in new[] { Old, Fgo, GrandOrder })
            Assert.Equal([Fgo, Old], graph.Synonyms(member).Order());
        Assert.Empty(graph.Synonyms(Fate));
        Assert.Empty(graph.Synonyms(Saber));
    }

    [Fact]
    public void Chains_resolve_to_the_last_target()
    {
        var graph = Graph(synonyms: [(Old, Fgo), (Fgo, GrandOrder)]);

        Assert.Equal(GrandOrder, graph.Resolve(Old));
        Assert.Equal(GrandOrder, graph.Resolve(Fgo));
        Assert.Equal(GrandOrder, graph.Resolve(GrandOrder));
        Assert.Equal(Saber, graph.Resolve(Saber));
        foreach (var member in new[] { Old, Fgo, GrandOrder })
        {
            Assert.Equal([Fgo, GrandOrder, Old], graph.Expand(member).Order());
            Assert.True(graph.HasRules(member));
        }

        Assert.False(graph.HasRules(Saber));
        Assert.False(TagGraph.Empty.HasRules(Saber));
        Assert.Equal([Saber], TagGraph.Empty.Expand(Saber));
    }

    [Fact]
    public void Parents_of_a_synonym_belong_to_its_preferred_tag()
    {
        var graph = Graph(synonyms: [(Fgo, GrandOrder)], parents: [(Fgo, Fate), (Fate, TypeMoon)]);

        Assert.Equal([Fate, TypeMoon], graph.Ancestors(GrandOrder));
        Assert.Equal([Fate, TypeMoon], graph.Ancestors(Fgo));
        Assert.Equal([Fate, TypeMoon, Fgo, GrandOrder], graph.Expand(TypeMoon).Order());
        Assert.Equal([new ShownTag(GrandOrder, true, []), new ShownTag(Fate, false, [GrandOrder]), new ShownTag(TypeMoon, false, [GrandOrder])],
            graph.Shown([Fgo, GrandOrder]), ShownComparer.Instance);
    }

    [Fact]
    public void Removing_a_rule_undoes_it()
    {
        (long, long)[] synonyms = [(Fgo, GrandOrder)];
        (long, long)[] parents = [(GrandOrder, Fate)];
        Assert.Equal([Fate, Fgo, GrandOrder], Graph(synonyms, parents).Expand(Fate).Order());

        var withoutSynonym = Graph(parents: parents);
        Assert.Equal(Fgo, withoutSynonym.Resolve(Fgo));
        Assert.Equal([Fate, GrandOrder], withoutSynonym.Expand(Fate).Order());

        var withoutParent = Graph(synonyms);
        Assert.Equal([Fate], withoutParent.Expand(Fate));
        Assert.Empty(withoutParent.Ancestors(Fgo));
    }

    public static TheoryData<string, long[]> Loops => new()
    {
        { "synonym of itself", [Saber, Saber] },
        { "parent of itself", [Saber, Saber] },
        { "two synonyms", [Fate, Saber, Fate] },
        { "parent of its own parent", [Fate, Saber, Fate] },
        { "parent through a synonym", [Fate, Saber, Fate] },
        { "synonym of its own grandparent", [Saber, Fate, TypeMoon, Saber] },
        { "synonym of its own grandchild", [Saber, Fate, TypeMoon, Saber] },
    };

    [Theory]
    [MemberData(nameof(Loops))]
    public void Loops_are_named(string rule, long[] loop)
    {
        var chain = Graph(parents: [(Saber, Fate), (Fate, TypeMoon)]);
        var found = rule switch
        {
            "synonym of itself" => TagGraph.Empty.LoopOfSynonym(Saber, Saber),
            "parent of itself" => TagGraph.Empty.LoopOfParent(Saber, Saber),
            "two synonyms" => Graph(synonyms: [(Saber, Fate)]).LoopOfSynonym(Fate, Saber),
            "parent of its own parent" => chain.LoopOfParent(Fate, Saber),
            "parent through a synonym" => Graph([(Fgo, Saber)], [(Saber, Fate)]).LoopOfParent(Fate, Fgo),
            "synonym of its own grandparent" => chain.LoopOfSynonym(TypeMoon, Saber),
            _ => chain.LoopOfSynonym(Saber, TypeMoon),
        };

        Assert.Equal(loop, found);
    }

    [Fact]
    public void A_rule_without_a_loop_is_free()
    {
        var graph = Graph(parents: [(Saber, Fate)]);

        Assert.Null(graph.LoopOfParent(Saber, TypeMoon));
        Assert.Null(graph.LoopOfParent(Fate, TypeMoon));
        Assert.Null(graph.LoopOfSynonym(Fgo, Saber));
    }

    [Fact]
    public void Shown_tags_name_the_nearest_given_tags()
    {
        var graph = Graph(parents: [(Saber, Fate), (Fate, TypeMoon), (TypeMoon, Nasu)]);

        Assert.Equal(
            [new ShownTag(Saber, true, []), new ShownTag(Fate, true, []), new ShownTag(TypeMoon, false, [Fate]), new ShownTag(Nasu, false, [Fate])],
            graph.Shown([Saber, Fate]), ShownComparer.Instance);
        Assert.Empty(graph.Shown([]));
    }

    [Fact]
    public void A_long_chain_does_not_overflow()
    {
        const int length = 100_000;
        var parents = Enumerable.Range(0, length).Select(i => ((long)i, (long)i + 1)).ToList();
        var graph = Graph(parents: parents);

        Assert.Equal(length, graph.Ancestors(0).Count);
        Assert.Equal(length + 1, graph.Expand(length).Count);
        Assert.Equal(length + 1, graph.Shown([0]).Count);
        Assert.Equal(length + 2, graph.LoopOfParent(length, 0)!.Count);

        var synonyms = Enumerable.Range(0, 2_000).Select(i => ((long)i, (long)i + 1)).ToList();
        Assert.Equal(2_000, Graph(synonyms).Resolve(0));
        Assert.Throws<InvalidDataException>(() => Graph(parents: [.. parents, (length, 0)]));
    }

    public static TheoryData<string> LoopedRules => new() { "synonyms", "parents", "parent of itself", "through a synonym" };

    [Theory]
    [MemberData(nameof(LoopedRules))]
    public void A_loop_in_the_rules_is_refused(string rules)
    {
        Assert.Throws<InvalidDataException>(() => rules switch
        {
            "synonyms" => Graph(synonyms: [(1, 2), (2, 3), (3, 1)]),
            "parents" => Graph(parents: [(4, 1), (1, 2), (2, 3), (3, 1)]),
            "parent of itself" => Graph(parents: [(1, 1)]),
            _ => Graph([(3, 1)], [(1, 2), (2, 3)]),
        });
    }

    [Fact]
    public void Matches_a_naive_model()
    {
        var random = new Random(11);
        var refused = 0;
        for (var round = 0; round < 2_000; round++)
        {
            var tags = random.Next(2, 11);
            var synonyms = new Dictionary<long, long>();
            var parents = new List<(long Child, long Parent)>();
            for (var op = random.Next(1, 16); op > 0; op--)
            {
                long a = random.Next(tags), b = random.Next(tags);
                var graph = TagGraph.Build(synonyms.Select(s => (s.Key, s.Value)), parents);
                var model = new Model(tags, synonyms, parents);
                if (random.Next(3) == 0)
                {
                    if (synonyms.ContainsKey(a)) continue;   // one target per tag
                    var (ra, rb) = (model.Resolve(a), model.Resolve(b));
                    var closes = ra == rb || model.Above[ra, rb] || model.Above[rb, ra];
                    var loop = graph.LoopOfSynonym(a, b);
                    Assert.Equal(closes, loop is not null);
                    if (loop is null) synonyms.Add(a, b);
                    else
                    {
                        refused++;
                        Assert.Equal(loop[0], loop[^1]);
                        if (ra != rb)
                            for (var i = 0; i < loop.Count - 2; i++) Assert.True(model.Direct[loop[i], loop[i + 1]]);
                    }
                }
                else
                {
                    var (c, p) = (model.Resolve(a), model.Resolve(b));
                    var loop = graph.LoopOfParent(a, b);
                    Assert.Equal(c == p || model.Above[p, c], loop is not null);
                    if (loop is null) parents.Add((a, b));
                    else
                    {
                        refused++;
                        Assert.Equal(loop[0], loop[^1]);
                        if (c != p)
                            for (var i = 1; i < loop.Count - 1; i++) Assert.True(model.Direct[loop[i], loop[i + 1]]);
                    }
                }
            }

            Check(tags, synonyms, parents, random);
        }

        Assert.True(refused > 1_000, $"only {refused} loops were tried");
    }

    private static void Check(int tags, Dictionary<long, long> synonyms, List<(long, long)> parents, Random random)
    {
        var graph = TagGraph.Build(synonyms.Select(s => (s.Key, s.Value)), parents);
        var model = new Model(tags, synonyms, parents);
        var all = Enumerable.Range(0, tags).Select(i => (long)i).ToList();
        foreach (var tag in all)
        {
            var top = model.Resolve(tag);
            Assert.Equal(top, graph.Resolve(tag));
            Assert.Equal(all.Where(a => model.Above[top, a]), graph.Ancestors(tag).Order());
            Assert.Equal(all.Where(u => model.Resolve(u) == top || model.Above[model.Resolve(u), top]), graph.Expand(tag).Order());
        }

        var given = all.Where(_ => random.Next(3) == 0).ToList();
        var own = given.Select(model.Resolve).Distinct().ToList();
        var shown = graph.Shown(given);
        Assert.Equal(own, shown.Where(s => s.Given).Select(s => s.Tag));
        Assert.All(shown.Where(s => s.Given), s => Assert.Empty(s.From));
        var added = shown.Where(s => !s.Given).ToList();
        Assert.Equal(all.Where(a => !own.Contains(a) && own.Any(o => model.Above[o, a])), added.Select(s => s.Tag).Order());
        foreach (var tag in added)
        {
            // Reached from a given tag without passing through another given tag.
            var nearest = own.Where(o => model.Reaches(o, tag.Tag, not: own));
            Assert.Equal(nearest.Order(), tag.From.Order());
        }
    }

    /// <summary>The rules read in the plainest way: follow synonyms one step at a time, and close the parent edges by Floyd–Warshall.</summary>
    private sealed class Model
    {
        private readonly Dictionary<long, long> _synonyms;
        private readonly int _tags;

        public Model(int tags, Dictionary<long, long> synonyms, List<(long, long)> parents)
        {
            (_tags, _synonyms) = (tags, synonyms);
            Direct = new bool[tags, tags];
            foreach (var (child, parent) in parents) Direct[Resolve(child), Resolve(parent)] = true;
            Above = (bool[,])Direct.Clone();
            for (var k = 0; k < tags; k++)
                for (var i = 0; i < tags; i++)
                    for (var j = 0; j < tags; j++)
                        Above[i, j] |= Above[i, k] && Above[k, j];
        }

        public bool[,] Direct { get; }

        /// <summary>Above[t, a]: a is a parent of t, direct or not.</summary>
        public bool[,] Above { get; }

        public long Resolve(long tag) => _synonyms.TryGetValue(tag, out var next) ? Resolve(next) : tag;

        public bool Reaches(long from, long to, List<long> not)
        {
            for (var next = 0; next < _tags; next++)
                if (Direct[from, next] && (next == to || (!not.Contains(next) && Reaches(next, to, not)))) return true;
            return false;
        }
    }

    private sealed class ShownComparer : IEqualityComparer<ShownTag>
    {
        public static ShownComparer Instance { get; } = new();

        public bool Equals(ShownTag? x, ShownTag? y) => x!.Tag == y!.Tag && x.Given == y.Given && x.From.SequenceEqual(y.From);

        public int GetHashCode(ShownTag obj) => obj.Tag.GetHashCode();
    }
}
