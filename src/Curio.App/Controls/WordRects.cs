using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Curio.App.Controls;

/// <summary>Where the words and buttons of a page stand, for a picture behind them that keeps clear of them.</summary>
internal static class WordRects
{
    /// <summary>The class of what a view draws as words without a text block: a lettering.</summary>
    private const string Lettering = "lettering";

    /// <summary>
    /// The shown texts, buttons, bars and marks in <paramref name="column"/>, in the coordinates of
    /// <paramref name="within"/>; a text only as wide as its words.
    /// </summary>
    public static List<Rect> Of(Visual column, Visual within)
    {
        var found = new List<Rect>();
        Add(column);
        return found;

        void Add(Visual visual)
        {
            if (!visual.IsVisible) return;
            if (visual is Button or ProgressBar or TextBlock || visual.Classes.Contains(Lettering))
            {
                if (visual.Bounds is { Width: > 0, Height: > 0 } && visual.TransformToVisual(within) is { } to)
                {
                    var own = visual is TextBlock text ? Words(text, text.Bounds.Size) : new Rect(visual.Bounds.Size);
                    found.Add(own.TransformToAABB(to));
                }

                return;
            }

            foreach (var child in visual.GetVisualChildren()) Add(child);
        }
    }

    /// <summary>The part of a text block of <paramref name="size"/> that its words cover.</summary>
    public static Rect Words(TextBlock text, Size size)
    {
        ArgumentNullException.ThrowIfNull(text);
        var wide = Math.Min(text.TextLayout.Width + text.Padding.Left + text.Padding.Right, size.Width);
        var left = text.TextAlignment switch
        {
            TextAlignment.Center => (size.Width - wide) / 2,
            TextAlignment.Right or TextAlignment.End => size.Width - wide,
            _ => 0,
        };
        return new Rect(left, 0, wide, size.Height);
    }
}
