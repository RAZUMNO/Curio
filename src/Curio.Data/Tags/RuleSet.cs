using Curio.Core.Tags;

namespace Curio.Data.Tags;

/// <summary>
/// Rules that new ones are checked against, one at a time. Stored rules that already hold a loop (a damaged library, which
/// opens with rules off) do not throw: those that close one are left out, so that the library can still be changed.
/// </summary>
internal sealed class RuleSet
{
    private readonly HashSet<long> _withTarget = [];   // every stored rule, also those left out of the graph
    private readonly Dictionary<long, long> _synonyms = [];
    private readonly HashSet<(long, long)> _parents = [];
    private readonly HashSet<(long, long)> _storedParents;
    private TagGraph? _graph;

    public RuleSet(IReadOnlyCollection<(long Tag, long Target)> synonyms, IReadOnlyCollection<(long Child, long Parent)> parents)
    {
        if (TryBuild(synonyms, parents) is { } graph)
        {
            foreach (var (tag, target) in synonyms) _synonyms[tag] = target;
            _parents.UnionWith(parents);
            _graph = graph;
        }
        else
        {
            foreach (var (tag, target) in synonyms) TryAddSynonym(tag, target);
            foreach (var (child, parent) in parents) TryAddParent(child, parent);
        }

        _withTarget.UnionWith(synonyms.Select(s => s.Tag));
        _storedParents = [.. parents];
    }

    /// <summary>The graph of the rules, or null when they hold a loop.</summary>
    public static TagGraph? TryBuild(IEnumerable<(long Tag, long Target)> synonyms, IEnumerable<(long Child, long Parent)> parents)
    {
        try
        {
            return TagGraph.Build(synonyms, parents);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Whether a rule, stored or added, gives the tag a target: it can take no other.</summary>
    public bool HasSynonym(long tag) => _withTarget.Contains(tag) || _synonyms.ContainsKey(tag);

    public bool HasParent(long child, long parent) => _storedParents.Contains((child, parent)) || _parents.Contains((child, parent));

    /// <summary>Adds the rule, or returns the loop it would close. The tag must have no target yet.</summary>
    public IReadOnlyList<long>? TryAddSynonym(long tag, long target)
    {
        var loop = Graph.LoopOfSynonym(tag, target);
        if (loop is not null) return loop;
        _synonyms.Add(tag, target);
        _graph = null;
        return null;
    }

    public IReadOnlyList<long>? TryAddParent(long child, long parent)
    {
        var loop = Graph.LoopOfParent(child, parent);
        if (loop is not null) return loop;
        _parents.Add((child, parent));
        _graph = null;
        return null;
    }

    private TagGraph Graph => _graph ??= TagGraph.Build(_synonyms.Select(s => (s.Key, s.Value)), _parents);
}
