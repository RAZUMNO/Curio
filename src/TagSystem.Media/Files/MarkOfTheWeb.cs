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
            foreach (var line in File.ReadLines(path + ":Zone.Identifier"))
            {
                if (line.StartsWith("ZoneId=", StringComparison.OrdinalIgnoreCase) && int.TryParse(line.AsSpan(7), out var z)) return z;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return null;
    }
}
