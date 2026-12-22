namespace Curio.Core.Search;

/// <summary>
/// The stable error codes a search chip can carry (<see cref="SearchChip.ErrorCode"/>). The App maps each code to its text
/// in <c>Strings.resx</c>; Core holds no user-visible text.
/// </summary>
public static class SearchErrors
{
    /// <summary><c>foo:bar</c>: no predicate called <c>foo</c>.</summary>
    public const string UnknownPredicate = "unknown_predicate";

    /// <summary>The value after the colon is empty, malformed, or too large.</summary>
    public const string BadValue = "bad_value";

    /// <summary>An operator (<c>&lt; &gt; &lt;= &gt;= =</c>) on a predicate that takes none (<c>type</c>, <c>name</c>, hashes).</summary>
    public const string BadOperator = "bad_operator";

    /// <summary>A name pattern with nothing but stars (<c>*</c>, <c>tag:*</c>).</summary>
    public const string BadPattern = "bad_pattern";

    /// <summary>A <c>md5:</c>, <c>sha256:</c> or <c>pixel:</c> value that is not 32 or 64 hex digits.</summary>
    public const string BadHash = "bad_hash";

    /// <summary>An <c>imported:</c> value that is neither <c>YYYY-MM-DD</c> nor a span such as <c>7d</c>.</summary>
    public const string BadDate = "bad_date";

    /// <summary>A <c>folder:</c> without a name, or with an empty one between slashes.</summary>
    public const string BadFolder = "bad_folder";

    /// <summary>A <c>(</c> without its <c>)</c>, a stray <c>)</c>, or a <c>|</c> outside a group.</summary>
    public const string UnbalancedGroup = "unbalanced_group";

    /// <summary>A quote that is never closed.</summary>
    public const string UnbalancedQuote = "unbalanced_quote";

    /// <summary><c>()</c> or an empty alternative such as <c>( a | )</c>.</summary>
    public const string EmptyGroup = "empty_group";

    /// <summary>More than 4,096 characters, 256 terms, or 16 levels of nesting.</summary>
    public const string TooComplex = "too_complex";
}
