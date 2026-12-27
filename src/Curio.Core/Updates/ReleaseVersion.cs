using System.Globalization;

namespace Curio.Core.Updates;

/// <summary>A version number of Curio: exactly <c>X.Y.Z</c>. Strict, because it also reads what came from the network.</summary>
public static class ReleaseVersion
{
    public static Version? Parse(string? text)
    {
        if (text?.Split('.') is not { Length: 3 } parts) return null;

        Span<ushort> numbers = stackalloc ushort[3];
        for (var i = 0; i < 3; i++)
        {
            // The digits are checked by hand: number parsing lets trailing null characters through.
            var part = parts[i];
            if (part.AsSpan().ContainsAnyExceptInRange('0', '9') || (part.Length > 1 && part[0] == '0')
                || !ushort.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
            {
                return null;
            }
        }

        return new Version(numbers[0], numbers[1], numbers[2]);
    }

    public static string Text(Version version) => version.ToString(3);
}
