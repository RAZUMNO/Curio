using System.Buffers;
using System.Text;
using Curio.Core.Text;

namespace Curio.Core.Tags;

/// <summary>A tag by its group and name, both canonical (<see cref="TagName.Canonical"/>). <see cref="Group"/> is "" for general.</summary>
public readonly record struct TagRef(string Group, string Name)
{
    public override string ToString() => Group.Length == 0 ? Name : $"{Group}:{Name}";
}

/// <summary>
/// What <see cref="TagName.Split"/> returns: the group typed as a prefix (canonical; null: none) and the text after it.
/// Not a tuple, because C# reserves the element name <c>Rest</c>.
/// </summary>
public readonly record struct TagSplit(string? Group, string Rest);

/// <summary>Tag and group names (spec §3.1).</summary>
public static class TagName
{
    public const int MaxLength = 200;

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        // Every search word, and the name of the group without a prefix.
        "name", "type", "width", "height", "size", "duration", "imported", "md5", "sha256", "pixel",
        "inbox", "archived", "trashed", "rating", "folder", "tag", "tags", "url", "general",
    };

    private static readonly SearchValues<char> NotInGroups = SearchValues.Create(":*()|\"");

    private static readonly SearchValues<char> Colons = SearchValues.Create(":\uFF1A\uFE55\uFE13");

    /// <summary>
    /// The form that names are matched and kept unique by: NFKC, control and bidi characters removed, lowercase, each run of
    /// whitespace and underscores one "_", none at the ends. A name typed as underscores only is kept. Null when nothing is
    /// left or more than <see cref="MaxLength"/> characters are.
    /// </summary>
    public static string? Canonical(string text)
    {
        var folded = Fold(text).Trim();
        var name = folded.AsSpan().ContainsAnyExcept('_') ? Join(folded).Trim('_') : folded;
        return name.Length is 0 or > MaxLength ? null : name;
    }

    /// <summary>
    /// What names are ordered by, so that the numbers in them count as numbers (zz2, zz3, zz19): each run of ASCII digits
    /// becomes '0', then the character '0' + the number of its significant digits, then those digits. Keys compare by code
    /// point, as SQLite's binary collation does. Names that differ only in leading zeros have one key: order ties by name.
    /// </summary>
    public static string SortKey(string canonicalName)
    {
        ArgumentNullException.ThrowIfNull(canonicalName);
        if (canonicalName.AsSpan().IndexOfAnyInRange('0', '9') < 0) return canonicalName;
        var key = new StringBuilder(canonicalName.Length + 8);
        var rest = canonicalName.AsSpan();
        while (rest.IndexOfAnyInRange('0', '9') is var start and >= 0)
        {
            key.Append(rest[..start]);
            rest = rest[start..];
            var length = rest.IndexOfAnyExceptInRange('0', '9');
            if (length < 0) length = rest.Length;
            var digits = rest[..length].TrimStart('0');
            if (digits.IsEmpty) digits = "0";
            // The count is one character: a name is at most MaxLength, so no surrogate comes of it.
            key.Append('0').Append((char)('0' + digits.Length)).Append(digits);
            rest = rest[length..];
        }

        return key.Append(rest).ToString();
    }

    /// <summary><see cref="Canonical"/> for a part of a name pattern: underscores at the ends stay and the length is free.</summary>
    public static string CanonicalPart(string text) => Join(Fold(text));

    /// <summary>The name as it is shown: what was typed, without control and bidi characters and outer blanks.</summary>
    public static string Display(string text) => DisplayText.SanitizeName(WellFormed(text)).Trim();

    /// <summary>
    /// Whether <paramref name="c"/> is typed as a colon: ':' and the forms that NFKC folds to it, such as the full-width '：'
    /// of a Japanese input method. A name with one of them reads like one with ':', so they split the same way.
    /// </summary>
    public static bool IsColon(char c) => Colons.Contains(c);

    /// <summary>
    /// Cuts at the first colon (<see cref="IsColon"/>) when what stands before it names one of the <paramref name="groups"/> (canonical names).
    /// Otherwise the colon belongs to the name: <see cref="TagSplit.Group"/> is null and <see cref="TagSplit.Rest"/> the whole text.
    /// </summary>
    public static TagSplit Split(string text, IReadOnlySet<string> groups)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(groups);
        var colon = text.AsSpan().IndexOfAny(Colons);
        return colon >= 0 && Canonical(text[..colon]) is { } group && groups.Contains(group)
            ? new TagSplit(group, text[(colon + 1)..])
            : new TagSplit(null, text);
    }

    /// <summary>Whether no group may have this name: a search word, or a name that could not be typed as a prefix.</summary>
    public static bool IsReserved(string group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return Reserved.Contains(group)
            || group.StartsWith('-')
            || group.AsSpan().ContainsAny(NotInGroups)
            || group.Any(char.IsWhiteSpace);
    }

    private static string Fold(string text)
    {
        var folded = DisplayText.SanitizeName(WellFormed(text).Normalize(NormalizationForm.FormKC));
        // Lowercasing, and the removal above, can leave letters and marks that compose ("J̌" only does as "ǰ"):
        // repeat until the form is stable, so that a canonical name is its own canonical name.
        while (true)
        {
            var next = folded.ToLowerInvariant().Normalize(NormalizationForm.FormKC);
            if (next == folded) return folded;
            folded = next;
        }
    }

    private static string Join(string text)
    {
        var joined = new StringBuilder(text.Length);
        var gap = false;
        foreach (var c in text)
        {
            if (c == '_' || char.IsWhiteSpace(c))
            {
                gap = true;
                continue;
            }

            if (gap) joined.Append('_');
            gap = false;
            joined.Append(c);
        }

        if (gap) joined.Append('_');
        return joined.ToString();
    }

    // Text from elsewhere can hold half a surrogate pair or a noncharacter, which Normalize refuses with an exception.
    private static string WellFormed(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var kept = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length;)
        {
            var whole = Rune.DecodeFromUtf16(text.AsSpan(i), out var rune, out var length) == OperationStatus.Done;
            if (whole && (rune.Value & 0xFFFE) != 0xFFFE && rune.Value is < 0xFDD0 or > 0xFDEF) kept.Append(text, i, length);
            i += length;
        }

        return kept.ToString();
    }
}
