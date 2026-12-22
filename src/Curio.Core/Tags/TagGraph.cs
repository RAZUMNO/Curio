namespace Curio.Core.Tags;

/// <summary>A tag of a file as the user sees it: given to the file, or there only because of a rule on the tags in <paramref name="From"/>.</summary>
public sealed record ShownTag(long Tag, bool Given, IReadOnlyList<long> From);

/// <summary>An immutable snapshot of the synonym and parent rules (spec §3.3). Files keep only the tags they were given; everything a rule adds is worked out here when reading.</summary>
public sealed class TagGraph
{
    public static TagGraph Empty { get; } = new([], []);

    private readonly Dictionary<long, long> _target;                 // synonym → its direct target
    private readonly Dictionary<long, List<long>> _synonyms = [];    // preferred tag → every synonym of it
    private readonly Dictionary<long, List<long>> _up = [];          // preferred child → preferred parents
    private readonly Dictionary<long, List<long>> _down = [];        // and back
    private readonly HashSet<long> _ruled = [];

    private TagGraph(Dictionary<long, long> target, IReadOnlyCollection<(long Child, long Parent)> parents)
    {
        _target = target;
        foreach (var (tag, to) in target)
        {
            Add(_synonyms, Resolve(tag), tag);
            _ruled.Add(tag);
            _ruled.Add(to);
        }

        foreach (var (child, parent) in parents)
        {
            var (c, p) = (Resolve(child), Resolve(parent));
            _ruled.Add(child);
            _ruled.Add(parent);
            if (_up.TryGetValue(c, out var known) && known.Contains(p)) continue;
            Add(_up, c, p);
            Add(_down, p, c);
        }
    }

    /// <summary>Builds the snapshot. The rules come from the database, where every rule was checked when it was added; a loop is a damaged database.</summary>
    /// <exception cref="InvalidDataException">The rules hold a loop.</exception>
    public static TagGraph Build(IEnumerable<(long Tag, long Target)> synonyms, IEnumerable<(long Child, long Parent)> parents)
    {
        var target = new Dictionary<long, long>();
        foreach (var (tag, to) in synonyms) target.Add(tag, to);
        foreach (var start in target.Keys)
        {
            var steps = 0;
            for (var at = start; target.TryGetValue(at, out var next); at = next)
                if (++steps > target.Count) throw new InvalidDataException("The tag synonyms hold a loop.");
        }

        var graph = new TagGraph(target, [.. parents]);
        var state = new Dictionary<long, bool>();   // false: on the path; true: done
        foreach (var root in graph._up.Keys)
        {
            var path = new Stack<(long Tag, int Next)>();
            if (state.ContainsKey(root)) continue;
            path.Push((root, 0));
            state[root] = false;
            while (path.Count > 0)
            {
                var (tag, next) = path.Pop();
                if (!graph._up.TryGetValue(tag, out var ups) || next == ups.Count)
                {
                    state[tag] = true;
                    continue;
                }

                path.Push((tag, next + 1));
                if (!state.TryGetValue(ups[next], out var done))
                {
                    state[ups[next]] = false;
                    path.Push((ups[next], 0));
                }
                else if (!done) throw new InvalidDataException("The tag parents hold a loop.");
            }
        }

        return graph;
    }

    public bool HasRules(long tag) => _ruled.Contains(tag);

    /// <summary>The preferred tag: the end of the synonym chain, or the tag itself.</summary>
    public long Resolve(long tag)
    {
        while (_target.TryGetValue(tag, out var next)) tag = next;
        return tag;
    }

    /// <summary>Every synonym of the preferred tag, direct or through other synonyms; without the tag itself.</summary>
    public IReadOnlyList<long> Synonyms(long tag) => _synonyms.TryGetValue(Resolve(tag), out var synonyms) ? synonyms : [];

    /// <summary>Every parent of the preferred tag, direct or not, nearest first; without the tag itself.</summary>
    public IReadOnlyList<long> Ancestors(long tag) => Walk(_up, Resolve(tag));

    /// <summary>Every tag that, given to a file, makes the file match <paramref name="tag"/>.</summary>
    public IReadOnlyList<long> Expand(long tag)
    {
        var top = Resolve(tag);
        var all = new List<long> { top };
        all.AddRange(Walk(_down, top));
        for (int i = 0, n = all.Count; i < n; i++)
            if (_synonyms.TryGetValue(all[i], out var synonyms)) all.AddRange(synonyms);
        return all;
    }

    /// <summary>The loop that <paramref name="tag"/> → <paramref name="target"/> as a synonym would close, as shown to the user, or null.</summary>
    public IReadOnlyList<long>? LoopOfSynonym(long tag, long target)
    {
        if (tag == target) return [tag, target];
        var (a, b) = (Resolve(tag), Resolve(target));
        if (a == b) return [tag, target, tag];
        return Path(a, b) is { } up ? [.. up, a] : Path(b, a) is { } down ? [.. down, b] : null;   // the two would be one tag above itself
    }

    /// <summary>The loop that the parent rule would close, or null.</summary>
    public IReadOnlyList<long>? LoopOfParent(long child, long parent)
    {
        if (child == parent) return [child, parent];
        var (c, p) = (Resolve(child), Resolve(parent));
        if (c == p) return [child, parent, child];
        return Path(p, c) is { } path ? [c, .. path] : null;
    }

    /// <summary>What a file with the <paramref name="given"/> tags shows: preferred forms, then the parents they bring.</summary>
    public IReadOnlyList<ShownTag> Shown(IEnumerable<long> given)
    {
        var own = new List<long>();
        var from = new Dictionary<long, List<long>>();
        foreach (var tag in given.Select(Resolve).Distinct()) own.Add(tag);
        foreach (var tag in own)
            foreach (var above in Walk(_up, tag, stopAt: own)) Add(from, above, tag);
        return [.. own.Select(t => new ShownTag(t, true, [])),
            .. from.Where(f => !own.Contains(f.Key)).Select(f => new ShownTag(f.Key, false, f.Value))];
    }

    // Breadth first. A given tag on the way (stopAt) is reached but not passed: what is above it is there because of that nearer tag.
    private static List<long> Walk(Dictionary<long, List<long>> edges, long start, List<long>? stopAt = null)
    {
        var found = new List<long>();
        var seen = new HashSet<long> { start };
        for (var i = -1; i < found.Count; i++)
        {
            var at = i < 0 ? start : found[i];
            if (i >= 0 && stopAt?.Contains(at) == true) continue;
            if (!edges.TryGetValue(at, out var next)) continue;
            foreach (var tag in next)
                if (seen.Add(tag)) found.Add(tag);
        }

        return found;
    }

    private List<long>? Path(long from, long to)
    {
        var came = new Dictionary<long, long> { [from] = from };
        var queue = new Queue<long>([from]);
        while (queue.TryDequeue(out var at))
        {
            if (at == to)
            {
                var path = new List<long> { at };
                while (at != from) path.Add(at = came[at]);
                path.Reverse();
                return path;
            }

            if (!_up.TryGetValue(at, out var ups)) continue;
            foreach (var up in ups)
                if (came.TryAdd(up, at)) queue.Enqueue(up);
        }

        return null;
    }

    private static void Add(Dictionary<long, List<long>> map, long key, long value)
    {
        if (map.TryGetValue(key, out var list)) list.Add(value);
        else map[key] = [value];
    }
}
