using System.Text;

namespace Curio.Core.Files;

/// <summary>Windows file-name rules, enforced on every OS (frame ST-2).</summary>
public static class WindowsPathRules
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "COM0", "LPT0", "CONIN$", "CONOUT$",
        // Superscript digits are reserved too (COM-superscript-1..3, LPT-superscript-1..3).
        "COM\u00B9", "COM\u00B2", "COM\u00B3", "LPT\u00B9", "LPT\u00B2", "LPT\u00B3",
    };

    public static bool IsValidFileName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 255) return false;
        if (name[^1] is '.' or ' ') return false;
        foreach (var c in name)
        {
            if (IsInvalidChar(c)) return false;
        }

        return !IsReservedName(name);
    }

    /// <summary>Whether no Windows file name may hold <paramref name="c"/>.</summary>
    public static bool IsInvalidChar(char c) => c < 32 || c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*';

    /// <summary>Whether Windows takes <paramref name="name"/> for a device: its part before the first dot is CON, NUL, COM1 and so on.</summary>
    public static bool IsReservedName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Reserved.Contains(name.Split('.')[0].TrimEnd(' '));
    }

    /// <summary>Strips C0/C1 controls and bidi formatting characters (ST-M1-10).</summary>
    public static string SanitizeForDisplay(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            if (c < 32 || (c >= '\u007F' && c <= '\u009F')) continue;
            if (c is '\u200E' or '\u200F' || (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069')) continue;
            sb.Append(c);
        }

        return sb.ToString();
    }
}
