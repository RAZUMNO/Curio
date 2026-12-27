using System.Globalization;
using Avalonia.Media;

namespace Curio.App.Controls;

/// <summary>
/// How tall a font's capitals and digits are. A line of text has more room above them than below, so text meant to look
/// centred is placed by this, not by its line.
/// </summary>
internal static class CapitalHeight
{
    // One font at one size is asked for over and over (every badge of a scrolled page), so the last answer is kept.
    private static (Typeface Face, double Size, double Height)? _last;

    public static double Of(Typeface face, double size)
    {
        if (_last is { } last && last.Size == size && last.Face == face) return last.Height;
        // A flat-topped capital standing on the baseline; Avalonia does not give the font's own figure.
        var letter = new FormattedText("H", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, Brushes.Transparent);
        var height = letter.Baseline - (letter.BuildGeometry(default)?.Bounds.Top ?? 0);
        _last = (face, size, height);
        return height;
    }
}
