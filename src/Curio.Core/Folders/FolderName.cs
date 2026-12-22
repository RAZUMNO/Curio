using System.Buffers;
using System.Text;
using Curio.Core.Text;

namespace Curio.Core.Folders;

/// <summary>Folder names (M2 spec §5.3): what may be typed, what a folder on disk becomes, and what keeps them apart.</summary>
public static class FolderName
{
    public const int MaxLength = 200;

    /// <summary>The name of a folder on disk of which nothing can be shown.</summary>
    public const string Fallback = "Folder";

    /// <summary>A typed name as it is kept; null when nothing is left, more than <see cref="MaxLength"/> is, or it holds a "/".</summary>
    public static string? Clean(string typed)
    {
        var name = Shown(typed);
        return name.Length is 0 or > MaxLength || name.Contains('/', StringComparison.Ordinal) ? null : name;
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

        return shown.Length == 0 ? Fallback : shown;
    }

    /// <summary>
    /// The form that names are matched and kept unique by: NFKC, trimmed, lowercase. It can hold a "/" (from a full-width
    /// one), so paths are compared name by name.
    /// </summary>
    public static string Key(string name)
    {
        var key = WellFormed(name).Normalize(NormalizationForm.FormKC);
        // Lowercasing can leave letters and marks that compose: repeat until a key is its own key.
        while (true)
        {
            var next = key.ToLowerInvariant().Normalize(NormalizationForm.FormKC);
            if (next == key) return key.Trim();
            key = next;
        }
    }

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
