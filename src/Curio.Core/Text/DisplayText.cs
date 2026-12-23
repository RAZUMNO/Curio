using System.Globalization;
using System.Text;

namespace Curio.Core.Text;

/// <summary>How file names that came from elsewhere are shown. Display only: stored names are kept as they arrived.</summary>
public static class DisplayText
{
    /// <summary>
    /// <paramref name="name"/> without control characters (C0, DEL, C1), the line and paragraph separators, and the
    /// characters that change the reading direction (which can make <c>exe.png</c> read as something else). Empty when
    /// nothing else is left; the caller says so in the user's language.
    /// </summary>
    public static string SanitizeName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var first = 0;
        while (first < name.Length && !IsStripped(name[first])) first++;
        if (first == name.Length) return name;
        var kept = new StringBuilder(name, 0, first, name.Length);
        for (var i = first + 1; i < name.Length; i++)
        {
            if (!IsStripped(name[i])) kept.Append(name[i]);
        }

        return kept.ToString();
    }

    /// <summary>Splits at the last dot that is not the first character; the extension is without the dot.</summary>
    public static (string Stem, string Extension) SplitName(string sanitized)
    {
        ArgumentNullException.ThrowIfNull(sanitized);
        var dot = sanitized.LastIndexOf('.');
        return dot > 0 ? (sanitized[..dot], sanitized[(dot + 1)..]) : (sanitized, "");
    }

    /// <summary>
    /// Format characters (bidi, zero width, byte order mark, tags), the line and paragraph separators and the Hangul fillers,
    /// which are letters that show nothing.
    /// </summary>
    public static bool IsInvisible(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
        || rune.Value is 0x115F or 0x1160 or 0x3164 or 0xFFA0;

    /// <summary>
    /// Whether a name of <paramref name="text"/> would look like a name at all: something in it is not blank, not a control
    /// and not invisible. Variation selectors, the combining grapheme joiner and the blank braille pattern are not format
    /// characters and may stay in a name that shows something (an emoji needs U+FE0F); alone they show nothing.
    /// </summary>
    public static bool HasSomethingToSee(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (var rune in text.EnumerateRunes())
        {
            if (!Rune.IsWhiteSpace(rune) && !Rune.IsControl(rune) && !IsInvisible(rune)
                && rune.Value is not (0x034F or 0x2800 or (>= 0x180B and <= 0x180F) or (>= 0xFE00 and <= 0xFE0F)
                    or (>= 0xE0100 and <= 0xE01EF)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsStripped(char c) =>
        char.IsControl(c)
        || c is '\u061C' or '\u200E' or '\u200F' or (>= '\u2028' and <= '\u202E') or (>= '\u2066' and <= '\u2069');
}
