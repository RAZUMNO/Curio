using System.Globalization;
using TagSystem.Core.Import;

namespace TagSystem.Media.Files;

/// <summary>Reads the Zone.Identifier stream Windows attaches to downloaded files (ST-M1-10).</summary>
public sealed class MarkOfTheWeb : IMarkOfTheWeb
{
    public int? ReadZone(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            return ParseZone(File.ReadLines(path + ":Zone.Identifier"));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return null;
    }

    /// <summary>
    /// Parses the stream INI-style: lines are trimmed, the key is compared case-insensitively around the first '=', the value is
    /// parsed with the invariant culture. If section headers are present, only <c>[ZoneTransfer]</c> counts; a key before any
    /// header is accepted. The first valid <c>ZoneId</c> wins; non-numeric or overflowing values yield null.
    /// </summary>
    internal static int? ParseZone(IEnumerable<string> lines)
    {
        var inZoneSection = true; // keys before any header are accepted
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                inZoneSection = line[1..^1].Trim().Equals("ZoneTransfer", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            var eq = line.IndexOf('=');
            if (!inZoneSection || eq < 0 || !line[..eq].Trim().Equals("ZoneId", StringComparison.OrdinalIgnoreCase)) continue;
            return int.TryParse(line[(eq + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var zone) ? zone : null;
        }

        return null;
    }
}
