namespace Curio.Core.Search;

/// <summary>What the parser knows about the library: the canonical names of its groups, the only prefixes of a tag.</summary>
public sealed record SearchVocabulary(IReadOnlySet<string> Groups)
{
    /// <summary>The groups every library has (0007_start.sql), for a parse without an open library.</summary>
    public static SearchVocabulary BuiltIn { get; } = new(new HashSet<string>(StringComparer.Ordinal) { "artist", "character", "series", "meta" });
}
