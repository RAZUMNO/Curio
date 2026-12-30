using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;

namespace Curio.App.Themes.Endfield;

/// <summary>
/// The facts in two columns, 1.3 to 1 as drawn, with a line under every row but the last and one between the columns,
/// drawn by the cells' own borders. A last fact without a neighbour takes both columns.
/// </summary>
public sealed class FactsColumns : Panel
{
    private const double LeftShare = 1.3 / 2.3;

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : 0;
        var height = 0.0;
        for (var i = 0; i < Children.Count; i += 2)
        {
            var row = 0.0;
            for (var j = i; j < Math.Min(i + 2, Children.Count); j++)
            {
                Line(j);
                Children[j].Measure(new Size(CellWidth(j, width), double.PositiveInfinity));
                row = Math.Max(row, Children[j].DesiredSize.Height);
            }

            height += row;
        }

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var y = 0.0;
        for (var i = 0; i < Children.Count; i += 2)
        {
            var last = Math.Min(i + 2, Children.Count);
            var row = Children[i].DesiredSize.Height;
            if (last - i == 2) row = Math.Max(row, Children[i + 1].DesiredSize.Height);
            var x = 0.0;
            for (var j = i; j < last; j++)
            {
                var width = CellWidth(j, finalSize.Width);
                Children[j].Arrange(new Rect(x, y, width, row));
                x += width;
            }

            y += row;
        }

        return finalSize;
    }

    private double CellWidth(int index, double width) =>
        index % 2 == 1 ? width - Math.Round(width * LeftShare)
        : index == Children.Count - 1 ? width
        : Math.Round(width * LeftShare);

    private void Line(int index)
    {
        if (Children[index] is not ContentPresenter cell) return;
        var lastRow = index / 2 == (Children.Count - 1) / 2;
        cell.BorderThickness = new Thickness(index % 2, 0, 0, lastRow ? 0 : 1);
    }
}
