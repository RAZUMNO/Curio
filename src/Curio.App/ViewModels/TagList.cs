using Curio.App.Services;
using Curio.Core.Tags;
using Curio.Data.Tags;

namespace Curio.App.ViewModels;

/// <summary>Tags as text, one per line with the group before a colon (<c>artist:wlop</c>): what is copied and pasted.</summary>
internal static class TagList
{
    internal const int MaxLines = 200;
    internal const int MaxLineLength = 200;

    /// <summary>
    /// The tags of the clipboard's <paramref name="text"/>, which is untrusted: empty when it holds none, null when it is no
    /// tag list (more than <see cref="MaxLines"/> lines, a longer line than <see cref="MaxLineLength"/>, or one that names
    /// no tag). All lines or none.
    /// </summary>
    public static IReadOnlyList<TagRequest>? Parse(string? text, IReadOnlyList<TagGroup> groups)
    {
        if (text is null) return [];
        // Before anything is split: nothing longer can pass, however large the clipboard is.
        if (text.Length > MaxLines * (MaxLineLength + 2)) return null;
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var count = lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;
        if (count > MaxLines) return null;

        var known = groups.Select(g => g.Name).ToHashSet(StringComparer.Ordinal);
        var tags = new List<TagRequest>();
        foreach (var line in lines)
        {
            if (line.Length > MaxLineLength) return null;
            if (string.IsNullOrWhiteSpace(line)) continue;
            var (group, rest) = TagName.Split(line, known);
            if (TagName.Canonical(rest) is not { } name) return null;
            tags.Add(new TagRequest(new TagRef(group ?? "", name), TagName.Display(rest)));
        }

        return tags;
    }

    /// <summary>The tags the file was given (not those only a rule adds), in the order of the groups, then by name.</summary>
    public static async Task<IReadOnlyList<string>> ReadAsync(LibraryHost host, long file, CancellationToken ct)
    {
        var given = await TagQueries.GivenAsync(host.Session.Db, [file], host.TagIndex.Graph, ct).ConfigureAwait(false);
        var tags = await TagQueries.GetAsync(host.Session.Db, [.. given.Given.Keys], ct).ConfigureAwait(false);
        var order = host.Tags.Groups.Select((g, i) => (g.Name, i)).ToDictionary(g => g.Name, g => g.i, StringComparer.Ordinal);
        return
        [
            .. tags.Values
                .OrderBy(t => order.GetValueOrDefault(t.Ref.Group, int.MaxValue))
                .ThenBy(t => TagName.SortKey(t.Ref.Name), StringComparer.Ordinal)
                .ThenBy(t => t.Ref.Name, StringComparer.Ordinal)
                .Select(t => t.Ref.ToString()),
        ];
    }
}
