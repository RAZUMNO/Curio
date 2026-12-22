using Curio.Core.Folders;

namespace Curio.Core.Tests;

public class FolderTreeTests
{
    private static FolderNode Node(long id, long? parent, string name, int position = 0) =>
        new(id, parent, name, FolderName.Key(name), position);

    [Fact]
    public void Tree_matches_a_naive_model()
    {
        string[] names = ["a", "b", "c", "d", "e"];
        var random = new Random(1);
        for (var round = 0; round < 2_000; round++)
        {
            var nodes = new List<FolderNode>();
            var count = random.Next(0, 13);
            for (var id = 1; id <= count; id++)
            {
                long? parent = id == 1 || random.Next(4) == 0 ? null : random.Next(1, id);
                // Names are unique under one parent, as the database keeps them.
                var free = names.Where(n => !nodes.Any(x => x.Parent == parent && x.Name == n)).ToArray();
                var name = free.Length == 0 ? $"n{id}" : free[random.Next(free.Length)];
                nodes.Add(Node(id, parent, name, random.Next(3)));
            }

            var tree = new FolderTree(nodes.OrderBy(_ => random.Next()));

            Assert.Equal(nodes.Count, tree.Count);
            Assert.Equal(Children(null), tree.Children(null));
            foreach (var node in nodes)
            {
                Assert.Equal(node, tree.Get(node.Id));
                Assert.Equal(Children(node.Id), tree.Children(node.Id));
                Assert.Equal(Path(node), tree.PathOf(node.Id));
                Assert.Equal(node, tree.Find([.. Path(node).Select(p => p.ToUpperInvariant())]));
                var below = tree.WithDescendants(node.Id);
                Assert.Equal(node.Id, below[0]);
                Assert.Equal(nodes.Where(x => Inside(x, node.Id)).Select(x => x.Id).Order(), below.Order());
                foreach (var other in nodes) Assert.Equal(Inside(node, other.Id), tree.IsInside(node.Id, other.Id));
            }

            foreach (var name in names)
                Assert.Equal(nodes.Where(n => n.Name == name).Select(n => n.Id).Order(), tree.Named(name.ToUpperInvariant()).Select(n => n.Id).Order());

            IEnumerable<FolderNode> Children(long? parent) => nodes.Where(n => n.Parent == parent).OrderBy(n => n.Position).ThenBy(n => n.Id);
            IEnumerable<string> Path(FolderNode n) =>
                n.Parent is { } p ? Path(nodes.Single(x => x.Id == p)).Append(n.Name) : [n.Name];
            bool Inside(FolderNode n, long ancestor) =>
                n.Id == ancestor || (n.Parent is { } p && Inside(nodes.Single(x => x.Id == p), ancestor));
        }
    }

    [Fact]
    public void Unknown_ids_and_paths_find_nothing()
    {
        var tree = new FolderTree([Node(1, null, "a")]);
        Assert.Null(tree.Get(9));
        Assert.Empty(tree.Children(9));
        Assert.Empty(tree.WithDescendants(9));
        Assert.Empty(tree.PathOf(9));
        Assert.False(tree.IsInside(9, 9));
        Assert.Null(tree.Find([]));
        Assert.Null(tree.Find(["b"]));
        Assert.Null(tree.Find(["a", "a"]));
        Assert.Equal(0, FolderTree.Empty.Count);
        Assert.Empty(FolderTree.Empty.Children(null));
    }

    [Fact]
    public void Orphans_and_loops_are_left_out()
    {
        var tree = new FolderTree(
        [
            Node(1, null, "top"), Node(2, 1, "kept"),
            Node(3, 99, "orphan"), Node(4, 3, "below-orphan"),
            Node(5, 6, "loop-a"), Node(6, 5, "loop-b"), Node(7, 6, "below-loop"), Node(8, 8, "self"),
        ]);

        Assert.Equal(2, tree.Count);
        Assert.Equal([1L, 2L], tree.WithDescendants(1));
        foreach (var id in new long[] { 3, 4, 5, 6, 7, 8 }) Assert.Null(tree.Get(id));
        Assert.Empty(tree.Named("loop-a"));
        Assert.Empty(tree.PathOf(7));
    }

    [Fact]
    public void Deep_trees_work()
    {
        const int depth = 5_000;
        var tree = new FolderTree(Enumerable.Range(1, depth).Reverse().Select(i => Node(i, i == 1 ? null : i - 1, "d")));

        Assert.Equal(depth, tree.Count);
        Assert.Equal(depth, tree.WithDescendants(1).Count);
        Assert.Equal(depth, tree.PathOf(depth).Count);
        Assert.Equal(depth, tree.Find([.. Enumerable.Repeat("D", depth)])?.Id);
        Assert.True(tree.IsInside(depth, 1));
        Assert.False(tree.IsInside(1, depth));
        Assert.Equal(depth, tree.Named("d").Count);
    }

    [Fact]
    public void Find_compares_part_by_part()
    {
        // A full-width slash folds to "/": the one name is not the path a/b.
        var tree = new FolderTree([Node(1, null, "a\uFF0Fb"), Node(2, null, "a"), Node(3, 2, "b"), Node(4, null, "Fate")]);

        Assert.Equal(3, tree.Find(["a", "b"])?.Id);
        Assert.Equal(1, tree.Find(["a\uFF0Fb"])?.Id);
        Assert.Equal(4, tree.Find([" \uFF26\uFF21\uFF34\uFF25 "])?.Id);
    }

    [Fact]
    public void Targets_compare_by_content()
    {
        var a = new FolderTarget(3, ["x", "y"]);
        var b = new FolderTarget(3, new List<string> { "x", "y" });

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.Single(new HashSet<FolderTarget> { a, b });
        Assert.NotEqual(a, new FolderTarget(4, ["x", "y"]));
        Assert.NotEqual(a, new FolderTarget(null, ["x", "y"]));
        Assert.NotEqual(a, new FolderTarget(3, ["x", "Y"]));
        Assert.NotEqual(a, new FolderTarget(3, ["x"]));
        Assert.Empty(new FolderTarget(3, []).Path);
        Assert.Throws<ArgumentException>(() => new FolderTarget(null, []));
    }
}
