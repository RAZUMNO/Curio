using Curio.Core.Tags;

namespace Curio.Core.Search;

/// <summary>Writing search text.</summary>
public static class SearchText
{
    /// <summary>
    /// The tag as a search term: as it is when the parser reads that back as this tag, otherwise <c>tag:"…"</c>. A name
    /// that starts with "-" or "_" is always quoted, so that it does not look left out.
    /// </summary>
    public static string QuoteTag(TagRef tag)
    {
        var plain = tag.ToString();
        if (plain is not ['-' or '_', ..] && ReadsBack(plain, tag)) return plain;
        return $"tag:\"{Escape(plain)}\"";
    }

    /// <summary>
    /// The whole term that finds the folder at <paramref name="path"/> (names from the top): <c>folder:Fate/Saber</c>, quoted
    /// when the parser would read it otherwise. A top folder called "none" is <c>folder:/none</c>.
    /// </summary>
    public static string QuoteFolder(IReadOnlyList<string> path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var value = string.Join('/', path);
        if (value.Equals("none", StringComparison.OrdinalIgnoreCase)) value = "/" + value;
        var plain = "folder:" + value;
        return ReadsBack(plain, path) ? plain : $"folder:\"{Escape(value)}\"";
    }

    private static string Escape(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    private static bool ReadsBack(string written, IReadOnlyList<string> path) =>
        Read(written, SearchVocabulary.BuiltIn) is FolderPredicate { Path: { } read }
        && read.SequenceEqual(path, StringComparer.Ordinal);

    // Tried between brackets: a word with an open bracket of its own would take the closing one of a group.
    private static bool ReadsBack(string written, TagRef tag)
    {
        var groups = new HashSet<string>(SearchVocabulary.BuiltIn.Groups, StringComparer.Ordinal);
        if (tag.Group.Length > 0) groups.Add(tag.Group);
        return Read(written, new SearchVocabulary(groups)) is TagPredicate read
            && read == new TagPredicate(tag.Group.Length == 0 ? null : tag.Group, tag.Name);
    }

    private static Predicate? Read(string written, SearchVocabulary vocabulary) =>
        SearchParser.Parse($"({written})", DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc, vocabulary).Query
            is AndNode { Terms: [PredicateNode node] }
            ? node.Predicate
            : null;
}
