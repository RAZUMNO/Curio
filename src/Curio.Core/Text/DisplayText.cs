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

    private static bool IsStripped(char c) =>
        char.IsControl(c)
        || c is '\u061C' or '\u200E' or '\u200F' or (>= '\u2028' and <= '\u202E') or (>= '\u2066' and <= '\u2069');
}
