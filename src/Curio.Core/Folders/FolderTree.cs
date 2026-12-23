namespace Curio.Core.Folders;

/// <summary>One folder. <see cref="Key"/> is <see cref="FolderName.Key"/> of <see cref="Name"/>.</summary>
public sealed record FolderNode(long Id, long? Parent, string Name, string Key, int Position);

/// <summary>
/// The library's folders, immutable. A folder whose parent is missing or that hangs in a loop (a damaged database) is left
/// out, and so is all below it. Nothing here recurses: a tree may be as deep as it likes.
/// </summary>
public sealed class FolderTree
{
    private readonly Dictionary<long, FolderNode> _nodes = [];
    private readonly Dictionary<long, List<FolderNode>> _children = [];
    private readonly Dictionary<(long? Parent, string Key), long> _byKey = [];
    private readonly ILookup<string, FolderNode> _byName;
    private readonly List<FolderNode> _top;

    public FolderTree(IEnumerable<FolderNode> nodes, long moves = 0)
    {
        Moves = moves;
        ArgumentNullException.ThrowIfNull(nodes);
        var top = new List<FolderNode>();
        var below = new Dictionary<long, List<FolderNode>>();
        foreach (var node in nodes.OrderBy(n => n.Position).ThenBy(n => n.Id))
        {
            if (node.Parent is not { } parent) top.Add(node);
            else if (below.TryGetValue(parent, out var siblings)) siblings.Add(node);
            else below.Add(parent, [node]);
        }

        // Only what is reached from the top is in the tree: level by level.
        _top = top;
        var reached = new List<FolderNode>();
        var queue = new Queue<FolderNode>(top);
        while (queue.TryDequeue(out var node))
        {
            if (!_nodes.TryAdd(node.Id, node)) continue;
            reached.Add(node);
            _byKey.TryAdd((node.Parent, node.Key), node.Id);
            if (!below.TryGetValue(node.Id, out var children)) continue;
            _children.Add(node.Id, children);
            foreach (var child in children) queue.Enqueue(child);
        }

        _byName = reached.ToLookup(n => n.Key, StringComparer.Ordinal);
    }

    public static FolderTree Empty { get; } = new([]);

    public int Count => _nodes.Count;

    /// <summary>The number of the latest rename or move written down when the tree was read; 0: none.</summary>
    public long Moves { get; }

    public FolderNode? Get(long id) => _nodes.GetValueOrDefault(id);

    /// <summary>The folders in <paramref name="parent"/> (null: at the top), in their order.</summary>
    public IReadOnlyList<FolderNode> Children(long? parent) =>
        parent is not { } id ? _top : _children.TryGetValue(id, out var children) ? children : [];

    /// <summary>The folder at this path from the top; null when there is none, and for an empty path.</summary>
    public FolderNode? Find(IReadOnlyList<string> path)
    {
        ArgumentNullException.ThrowIfNull(path);
        long? at = null;
        foreach (var name in path)
        {
            if (!_byKey.TryGetValue((at, FolderName.Key(name)), out var next)) return null;
            at = next;
        }

        return at is { } id ? _nodes[id] : null;
    }

    /// <summary>The folder first, then all below it; nothing for an unknown id.</summary>
    public IReadOnlyList<long> WithDescendants(long id)
    {
        var all = new List<long>();
        if (!_nodes.ContainsKey(id)) return all;
        var open = new Stack<long>([id]);
        while (open.TryPop(out var next))
        {
            all.Add(next);
            var children = Children(next);
            for (var i = children.Count - 1; i >= 0; i--) open.Push(children[i].Id);
        }

        return all;
    }

    /// <summary>The names from the top down to this folder; empty for an unknown id.</summary>
    public IReadOnlyList<string> PathOf(long id)
    {
        var path = new List<string>();
        for (var node = Get(id); node is not null; node = node.Parent is { } parent ? Get(parent) : null) path.Add(node.Name);
        path.Reverse();
        return path;
    }

    /// <summary>Whether <paramref name="id"/> is <paramref name="ancestor"/> or lies below it.</summary>
    public bool IsInside(long id, long ancestor)
    {
        for (var node = Get(id); node is not null; node = node.Parent is { } parent ? Get(parent) : null)
        {
            if (node.Id == ancestor) return true;
        }

        return false;
    }

    /// <summary>Every folder of this name, those nearest the top first.</summary>
    public IReadOnlyList<FolderNode> Named(string name) => [.. _byName[FolderName.Key(name)]];
}
