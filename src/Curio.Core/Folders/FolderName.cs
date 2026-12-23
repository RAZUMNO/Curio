using System.Buffers;
using System.Globalization;
using System.Text;
using Curio.Core.Text;

namespace Curio.Core.Folders;

/// <summary>Folder names (M2 spec §5.3): what may be typed, what a folder on disk becomes, and what keeps them apart.</summary>
public static class FolderName
{
    public const int MaxLength = 200;

    /// <summary>The name of a folder on disk of which nothing can be shown.</summary>
    public const string Fallback = "Folder";

    private static readonly SearchValues<char> ZeroWidth = SearchValues.Create("\u200B\u200C\u200D\u2060\uFEFF");

    /// <summary>A typed name as it is kept; null when nothing is left, more than <see cref="MaxLength"/> is, or it holds a "/".</summary>
    public static string? Clean(string typed)
    {
        var name = Shown(typed);
        return !DisplayText.HasSomethingToSee(name) || name.Length > MaxLength || name.Contains('/', StringComparison.Ordinal) ? null : name;
    }

    /// <summary>A folder's name from disk as a name that <see cref="Clean"/> takes. Never fails.</summary>
    public static string FromDisk(string name)
    {
        var shown = Shown(name).Replace('/', '_');
        if (shown.Length > MaxLength)
        {
            var cut = char.IsHighSurrogate(shown[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
            shown = shown[..cut].TrimEnd();
        }

        return DisplayText.HasSomethingToSee(shown) ? shown : Fallback;
    }

    /// <summary>
    /// The form that names are matched and kept unique by: NFKC, trimmed, lowercase, without zero-width characters (but for
    /// the joiner of an emoji sequence). It can hold a "/" (from a full-width one), so paths are compared name by name.
    /// </summary>
    public static string Key(string name)
    {
        var key = WithoutZeroWidth(WellFormed(name)).Normalize(NormalizationForm.FormKC);
        // Lowercasing can leave letters and marks that compose: repeat until a key is its own key.
        while (true)
        {
            var next = key.ToLowerInvariant().Normalize(NormalizationForm.FormKC);
            if (next == key) return key.Trim();
            key = next;
        }
    }

    // Zero width space, non-joiner, joiner, word joiner and byte order mark: two names that differ by them look the same.
    private static string WithoutZeroWidth(string text)
    {
        if (text.AsSpan().IndexOfAny(ZeroWidth) < 0) return text;
        var kept = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (!ZeroWidth.Contains(text[i]) || (text[i] == '\u200D' && JoinsEmoji(text, i))) kept.Append(text[i]);
        }

        return kept.ToString();
    }

    // Between a picture (maybe with its variation selector or skin tone) and the next picture.
    private static bool JoinsEmoji(string text, int at) =>
        Rune.DecodeLastFromUtf16(text.AsSpan(0, at), out var before, out _) == OperationStatus.Done
        && (before.Value is 0xFE0F or (>= 0x1F3FB and <= 0x1F3FF) || Rune.GetUnicodeCategory(before) == UnicodeCategory.OtherSymbol)
        && Rune.DecodeFromUtf16(text.AsSpan(at + 1), out var after, out _) == OperationStatus.Done
        && Rune.GetUnicodeCategory(after) == UnicodeCategory.OtherSymbol;

    private static string Shown(string name) => DisplayText.SanitizeName(WellFormed(name)).Trim();

    // Names from disk can hold half a surrogate pair or a noncharacter, which Normalize refuses with an exception.
    private static string WellFormed(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var kept = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length;)
        {
            var whole = Rune.DecodeFromUtf16(text.AsSpan(i), out var rune, out var length) == OperationStatus.Done;
            if (whole && (rune.Value & 0xFFFE) != 0xFFFE && rune.Value is < 0xFDD0 or > 0xFDEF) kept.Append(text, i, length);
            else kept.Append('\uFFFD');
            i += length;
        }

        return kept.ToString();
    }
}
