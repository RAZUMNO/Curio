using Curio.App.ViewModels;
using Curio.Core.Tags;
using Curio.Data.Tags;

namespace Curio.App.Tests;

/// <summary>Tags the test lists by hand. A test can hold back the answer for one typed text and give it later.</summary>
internal sealed class FakeTagSource : ITagSource
{
    private readonly List<(TagRef Ref, string Display, long Files)> _tags = [];
    private long _nextId;

    public List<TagGroup> GroupList { get; } =
    [
        new(1, "", "general", "blue", 0, true),
        new(2, "artist", "artist", "red", 1, true),
        new(3, "character", "character", "green", 2, true),
        new(4, "series", "series", "purple", 3, true),
    ];

    public IReadOnlyList<TagGroup> Groups => GroupList;

    public List<string> Queries { get; } = [];

    public Dictionary<string, TaskCompletionSource> Held { get; } = [];

    public Dictionary<string, TagRef> Closest { get; } = [];

    /// <summary>Lookups by name that answer only when the test says so.</summary>
    public Dictionary<string, TaskCompletionSource> HeldFinds { get; } = [];

    public List<TagRef> Recent { get; } = [];

    public Exception? Failure { get; set; }

    public FakeTagSource Add(string name, string group = "", long files = 1)
    {
        _tags.Add((new TagRef(group, name), name, files));
        return this;
    }

    public async Task<IReadOnlyList<TagSuggestion>> SuggestAsync(string typed, int limit, CancellationToken ct)
    {
        Queries.Add("suggest " + typed);
        if (Failure is not null) throw Failure;
        if (Held.TryGetValue(typed, out var held)) await held.Task;   // deliberately deaf to ct: a late answer
        return [.. _tags.Where(t => t.Ref.Name.Contains(typed, StringComparison.Ordinal)).Take(limit).Select(Suggestion)];
    }

    public Task<IReadOnlyList<TagSuggestion>> RecentAsync(int limit, CancellationToken ct)
    {
        Queries.Add("recent");
        return Task.FromResult<IReadOnlyList<TagSuggestion>>([.. Recent.Take(limit).Select(r => Suggestion(_tags.Single(t => t.Ref == r)))]);
    }

    public async Task<TagInfo?> FindAsync(string? group, string name, CancellationToken ct)
    {
        Queries.Add($"find {group ?? "*"}:{name}");
        if (Failure is not null) throw Failure;
        if (HeldFinds.TryGetValue(name, out var held)) await held.Task;   // deaf to ct: a late answer
        var canonical = TagName.Canonical(name);
        var found = _tags.Where(t => t.Ref.Name == canonical && (group is null || t.Ref.Group == group)).OrderBy(t => t.Ref.Group.Length).ToList();
        return found.Count == 0 ? null : new TagInfo(_tags.IndexOf(found[0]), found[0].Ref, found[0].Display, found[0].Files, null);
    }

    public Task<TagSuggestion?> ClosestAsync(string typed, CancellationToken ct)
    {
        Queries.Add("closest " + typed);
        return Task.FromResult(Closest.TryGetValue(typed, out var r) ? Suggestion(_tags.Single(t => t.Ref == r)) : null);
    }

    private TagSuggestion Suggestion((TagRef Ref, string Display, long Files) t) => new(++_nextId, t.Ref, t.Display, t.Files, null);
}
