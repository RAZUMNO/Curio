using System.Buffers;
using System.Globalization;
using System.Text;
using Curio.Core.Files;
using Curio.Core.Library;
using Curio.Core.Text;

namespace Curio.Core.Export;

/// <summary>
/// File and folder names for export (spec §8.2). Names come from tags and arrival names, so they are hostile input: whatever
/// goes in, every part that comes out is a valid Windows file name and never "." or "..". Lengths are UTF-16 units.
/// </summary>
public static class ExportNames
{
    public const int MaxPart = 120;
    public const int MaxPath = 240;

    private const int MinShortened = 8;
    private const string Fallback = "_";
    private const int ClassIdLength = 38; // {8-4-4-4-12}

    /// <summary>One folder or file name made from <paramref name="raw"/>, at most <see cref="MaxPart"/> long.</summary>
    public static string Part(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        return Fit(Clean(raw), MaxPart);
    }

    /// <summary>
    /// The path below <paramref name="target"/>, with "/" between the parts: the <paramref name="folders"/>, then the
    /// <paramref name="parts"/>, of which the last is the file name, then "." and the stored <paramref name="ext"/>. Null when
    /// the full path cannot be kept within <see cref="MaxPath"/>, or when <paramref name="ext"/> is not an extension that the
    /// library stores. The caller passes the stored extension: an empty one is not refused and adds nothing.
    /// </summary>
    public static string? Join(string target, IReadOnlyList<string> folders, IReadOnlyList<string> parts, string ext)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(ext);
        if (ext.Length > 0 && !ExtensionPolicy.IsValidExtension(ext)) return null;

        var path = new StringBuilder();
        foreach (var folder in folders.Concat(parts.SkipLast(1))) path.Append(Part(folder)).Append('/');

        var suffix = ext.Length == 0 ? "" : "." + ext;
        var stem = Fit(Clean(parts.Count == 0 ? "" : parts[^1]), MaxPart - suffix.Length);
        var room = Room(target) - path.Length - suffix.Length;
        if (stem.Length > room)
        {
            if (room < MinShortened) return null;
            stem = Fit(stem, room);
        }

        return path.Append(stem).Append(suffix).ToString();
    }

    /// <summary>
    /// <paramref name="relPath"/> (from <see cref="Join"/>) with " (n)" before the extension, for the path below
    /// <paramref name="target"/>. The name is shortened so that it stays within <see cref="MaxPart"/> and the full path within
    /// <see cref="MaxPath"/>; null when the full path cannot be kept within it.
    /// </summary>
    public static string? Numbered(string target, string relPath, int n)
    {
        ArgumentNullException.ThrowIfNull(target);
        var (path, fits) = Number(relPath, n, Room(target));
        return fits ? path : null;
    }

    // What is left of MaxPath below the target and its separator ("D:\" already ends with one).
    private static int Room(string target) => MaxPath - target.AsSpan().TrimEnd("/\\").Length - 1;

    private static (string Path, bool Fits) Number(string relPath, int n, int maxLength)
    {
        ArgumentNullException.ThrowIfNull(relPath);
        ArgumentOutOfRangeException.ThrowIfNegative(n);
        var slash = relPath.LastIndexOf('/');
        var folders = relPath[..(slash + 1)];
        var (stem, ext) = DisplayText.SplitName(relPath[(slash + 1)..]);
        var suffix = string.Create(CultureInfo.InvariantCulture, $" ({n})") + (ext.Length == 0 ? "" : "." + ext);

        var room = Math.Min(MaxPart, maxLength - folders.Length) - suffix.Length;
        if (stem.Length > room) stem = Fit(stem, Math.Max(room, MinShortened));
        var path = folders + stem + suffix;
        return (path, path.Length <= maxLength && stem.Length + suffix.Length <= MaxPart);
    }

    // Controls, characters that Windows refuses and broken UTF-16 become "_"; bidi and invisible characters go.
    private static string Clean(string raw)
    {
        var kept = new StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length;)
        {
            var whole = Rune.DecodeFromUtf16(raw.AsSpan(i), out var rune, out var length) == OperationStatus.Done;
            if (!whole || Rune.IsControl(rune) || IsNoncharacter(rune.Value)
                || (rune.IsBmp && WindowsPathRules.IsInvalidChar((char)rune.Value)))
            {
                kept.Append('_');
            }
            else if (!IsInvisible(rune))
            {
                kept.Append(raw, i, length);
            }

            i += length;
        }

        return DisplayText.SanitizeName(kept.ToString());
    }

    private static bool IsNoncharacter(int value) => (value & 0xFFFE) == 0xFFFE || value is >= 0xFDD0 and <= 0xFDEF;

    // Format characters (bidi, zero width, byte order mark, tags), the line separators and the Hangul fillers, which are
    // letters that show nothing.
    private static bool IsInvisible(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
        || rune.Value is 0x115F or 0x1160 or 0x3164 or 0xFFA0;

    // A cleaned name cut to max units, never inside a surrogate pair, with no dot or space at the end, with something to
    // see, not a device name and not ending in a class id. The order matters: a cut can leave any of these.
    private static string Fit(string cleaned, int max)
    {
        var name = Cut(cleaned, max);
        if (!HasSomethingToSee(name)) return Fallback;
        if (WindowsPathRules.IsReservedName(name)) name = Cut(Fallback + name, max);
        return WithoutClassId(name);
    }

    // Variation selectors, the combining grapheme joiner and the blank braille pattern are not format characters and stay in
    // a name that shows something (an emoji needs U+FE0F); a name of nothing else would look like no name at all.
    private static bool HasSomethingToSee(string name)
    {
        foreach (var rune in name.EnumerateRunes())
        {
            if (!Rune.IsWhiteSpace(rune)
                && rune.Value is not (0x034F or 0x2800 or (>= 0x180B and <= 0x180F) or (>= 0xFE00 and <= 0xFE0F)
                    or (>= 0xE0100 and <= 0xE01EF)))
            {
                return true;
            }
        }

        return false;
    }

    // Explorer shows "name.{class id}" as a shell object instead of the folder or file that it is.
    private static string WithoutClassId(string name)
    {
        var dot = name.Length - ClassIdLength - 1;
        return dot >= 0 && name[dot] == '.' && Guid.TryParseExact(name.AsSpan(dot + 1), "B", out _)
            ? string.Concat(name.AsSpan(0, dot), "_", name.AsSpan(dot + 1))
            : name;
    }

    private static string Cut(string text, int max)
    {
        var length = Math.Min(text.Length, max);
        if (length > 0 && length < text.Length && char.IsHighSurrogate(text[length - 1])) length--;
        return text[..length].TrimEnd(' ', '.');
    }
}
