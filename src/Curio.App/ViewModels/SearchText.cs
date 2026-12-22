using Curio.Core.Search;
using Curio.Core.Tags;

namespace Curio.App.ViewModels;

/// <summary>Writing search text.</summary>
internal static class SearchText
{
    /// <summary>
    /// The tag as a search term: as it is when the parser reads that back as this tag, otherwise <c>tag:"…"</c>. A name
    /// that starts with "-" or "_" is always quoted, so that it does not look left out.
    /// </summary>
    public static string QuoteTag(TagRef tag)
    {
        var plain = tag.ToString();
        if (plain is not ['-' or '_', ..] && ReadsBack(plain, tag)) return plain;
        var escaped = plain.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
        return $"tag:\"{escaped}\"";
    }

    // Tried between brackets: a word with an open bracket of its own would take the closing one of a group.
    private static bool ReadsBack(string written, TagRef tag)
    {
        var groups = new HashSet<string>(SearchVocabulary.BuiltIn.Groups, StringComparer.Ordinal);
        if (tag.Group.Length > 0) groups.Add(tag.Group);
        var query = SearchParser.Parse($"({written})", DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc, new SearchVocabulary(groups)).Query;
        return query is AndNode { Terms: [PredicateNode { Predicate: TagPredicate read }] }
            && read == new TagPredicate(tag.Group.Length == 0 ? null : tag.Group, tag.Name);
    }
}
