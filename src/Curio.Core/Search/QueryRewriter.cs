using System.Text;
using Curio.Core.Folders;
using Curio.Core.Tags;

namespace Curio.Core.Search;

/// <summary>
/// Follows a rename inside a saved search text (M2 spec §5.4): only the terms that name what was renamed are written anew,
/// all else stays character for character. A text that would grow past the parser's limits stays as it was. When nothing
/// changes, the same string is returned.
/// </summary>
public static class QueryRewriter
{
    /// <summary>
    /// <paramref name="renamed"/> maps each renamed (moved, merged) tag to what it is now; <paramref name="before"/> holds the
    /// groups the text was written with. A bare name means the tag of that name in any group: it gets every new name, and
    /// keeps the old one too while <paramref name="nameStillUsed"/> says that another tag has it. A new name that another tag
    /// has too (<paramref name="nameShared"/>) is written with the group of the renamed one, so that it finds no more than
    /// before; a general tag has no such form and stays bare.
    /// </summary>
    public static string Tags(
        string text, SearchVocabulary before, IReadOnlyDictionary<TagRef, TagRef> renamed, Func<string, bool> nameStillUsed,
        Func<TagRef, bool>? nameShared = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(renamed);
        ArgumentNullException.ThrowIfNull(nameStillUsed);

        // The groups a new name may be read with: those of the text and those the tags are in now.
        var groups = new HashSet<string>(before.Groups, StringComparer.Ordinal);
        groups.UnionWith(renamed.Values.Select(t => t.Group).Where(g => g.Length > 0));
        var byName = renamed.ToLookup(r => r.Key.Name, r => r.Value, StringComparer.Ordinal);

        var edits = new List<(int Start, int Length, string Written)>();
        foreach (var term in Parse(text, before).Tags)
        {
            var written = term.Group is { } group
                ? renamed.TryGetValue(new TagRef(group, term.Name), out var to) && to != new TagRef(group, term.Name)
                  && Writable(to, groups)
                    ? SearchText.QuoteTag(to)
                    : null
                : Bare(term.Name, [.. byName[term.Name]], groups, nameStillUsed, nameShared);
            if (written is not null) edits.Add((term.Start, term.Length, written));
        }

        return Apply(text, before, edits);
    }

    /// <summary>Every <c>folder:</c> term at or below the path <paramref name="from"/> gets <paramref name="to"/> as its beginning.</summary>
    public static string Folder(string text, SearchVocabulary vocabulary, IReadOnlyList<string> from, IReadOnlyList<string> to)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(vocabulary);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (from.Count == 0 || from.SequenceEqual(to, StringComparer.Ordinal)) return text;

        var old = from.Select(FolderName.Key).ToArray();
        var edits = new List<(int Start, int Length, string Written)>();
        foreach (var term in Parse(text, vocabulary).Folders)
        {
            if (term.Path.Count < old.Length || !term.Path.Take(old.Length).Select(FolderName.Key).SequenceEqual(old)) continue;
            edits.Add((term.Start, term.Length, SearchText.QuoteFolder([.. to, .. term.Path.Skip(old.Length)])));
        }

        return Apply(text, vocabulary, edits);
    }

    // A general tag "studio:x" cannot be written: any form of it reads as x in the group studio.
    private static bool Writable(TagRef tag, HashSet<string> groups) =>
        tag.Group.Length > 0 || TagName.Split(tag.Name, groups).Group is null;

    // What a term without a group becomes; null: it stays.
    private static string? Bare(
        string name, TagRef[] targets, HashSet<string> groups, Func<string, bool> nameStillUsed, Func<TagRef, bool>? nameShared)
    {
        var names = targets.Select(t => t.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (names.Count == 0) return null;
        // The old name comes first: kept when one of the tags still has it, or another tag does.
        if (names.Remove(name) || (names.Count > 0 && nameStillUsed(name))) names.Insert(0, name);
        if (names.Count == 1 && names[0] == name) return null;

        var written = new List<string>(names.Count);
        foreach (var each in names)
        {
            var named = targets.Where(t => t.Name == each).Distinct().OrderBy(t => t.Group, StringComparer.Ordinal).ToList();
            if (each != name && nameShared is not null && named.TrueForAll(t => t.Group.Length > 0) && named.Exists(t => nameShared(t)))
            {
                written.AddRange(named.Select(SearchText.QuoteTag));
            }
            else if (Writable(new TagRef("", each), groups))
            {
                written.Add(SearchText.QuoteTag(new TagRef("", each)));
            }
            // "studio:x" alone reads as x in the group studio. With its own group in front it can be written.
            else if (targets.FirstOrDefault(t => t.Name == each && t.Group.Length > 0) is { Name: not null } target)
            {
                written.Add(SearchText.QuoteTag(target));
            }
            else
            {
                return null;
            }
        }

        return written.Count == 1 ? written[0] : $"({string.Join('|', written)})";
    }

    // The edits are in the order of the text; they are made from its end, so that the places before stay right.
    private static string Apply(string text, SearchVocabulary vocabulary, List<(int Start, int Length, string Written)> edits)
    {
        if (edits.Count == 0) return text;
        var result = new StringBuilder(text);
        foreach (var (start, length, written) in edits.OrderByDescending(e => e.Start))
            result.Remove(start, length).Insert(start, written);

        var rewritten = result.ToString();
        if (rewritten == text || Parse(rewritten, vocabulary).Chips.Any(c => c.ErrorCode == SearchErrors.TooComplex)) return text;
        return rewritten;
    }

    // The time and zone matter to imported: only, which is never rewritten.
    private static ParseResult Parse(string text, SearchVocabulary vocabulary) =>
        SearchParser.Parse(text, DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc, vocabulary);
}
