using Avalonia;
using Avalonia.Controls;

namespace Curio.App.Controls;

/// <summary>
/// Its children side by side over its whole width: each as wide as it wants, and what is left shared alike. When they do
/// not fit, each gets the same share of the lack.
/// </summary>
public sealed class SpreadPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0, height = 0;
        foreach (var child in Children)
        {
            child.Measure(Size.Infinity);
            width += child.DesiredSize.Width;
            height = Math.Max(height, child.DesiredSize.Height);
        }

        return new Size(Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count == 0) return finalSize;
        var share = (finalSize.Width - Children.Sum(c => c.DesiredSize.Width)) / Children.Count;
        var at = 0d;
        foreach (var child in Children)
        {
            var width = Math.Max(0, child.DesiredSize.Width + share);
            child.Arrange(new Rect(at, 0, width, finalSize.Height));
            at += width;
        }

        return finalSize;
    }
}
