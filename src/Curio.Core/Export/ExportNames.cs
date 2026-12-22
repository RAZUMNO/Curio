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
    /// library stores.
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
    /// <paramref name="relPath"/> (from <see cref="Join"/>) with " (n)" before the extension. The name is shortened so that it
    /// stays within <see cref="MaxPart"/> and the relative path within <see cref="MaxPath"/>. Use the overload with the target
    /// for a path that is going to be written: only that one can hold the full path to the limit.
    /// </summary>
    public static string Numbered(string relPath, int n) => Number(relPath, n, MaxPath).Path;

    /// <summary>
    /// <see cref="Numbered(string, int)"/> for the path below <paramref name="target"/>: null when the full path cannot be
    /// kept within <see cref="MaxPath"/>.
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

    // A cleaned name cut to max units, never inside a surrogate pair, with no dot or space at the end, not empty and not a
    // device name. The order matters: the cut can leave any of the three.
    private static string Fit(string cleaned, int max)
    {
        var name = Cut(cleaned, max);
        if (name.Length == 0) return Fallback;
        return WindowsPathRules.IsReservedName(name) ? Cut(Fallback + name, max) : name;
    }

    private static string Cut(string text, int max)
    {
        var length = Math.Min(text.Length, max);
        if (length > 0 && length < text.Length && char.IsHighSurrogate(text[length - 1])) length--;
        return text[..length].TrimEnd(' ', '.');
    }
}
