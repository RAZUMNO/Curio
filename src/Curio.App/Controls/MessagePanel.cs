using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Curio.App.Controls;

/// <summary>
/// A message's text, actions and close button: in one line while the text gets <see cref="LeastTextWidth"/> (or all of
/// itself, when it is shorter), else the actions go under the text. The close button stays beside the text.
/// </summary>
public sealed class MessagePanel : Panel
{
    public static readonly StyledProperty<double> SpacingProperty = StackPanel.SpacingProperty.AddOwner<MessagePanel>();
    public static readonly StyledProperty<double> LeastTextWidthProperty =
        AvaloniaProperty.Register<MessagePanel, double>(nameof(LeastTextWidth));

    private bool _under;

    static MessagePanel() => AffectsMeasure<MessagePanel>(SpacingProperty, LeastTextWidthProperty);

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    public double LeastTextWidth
    {
        get => GetValue(LeastTextWidthProperty);
        set => SetValue(LeastTextWidthProperty, value);
    }

    /// <summary>The narrowest the panel holds everything in one line, as of the last measure.</summary>
    internal double LeastWidth { get; private set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children is not [var text, var actions, var close]) return default;
        actions.Measure(Size.Infinity);
        close.Measure(Size.Infinity);
        // First without a limit, for what the whole text takes.
        text.Measure(Size.Infinity);
        var side = close.DesiredSize.Width + Gap(close);
        var beside = side + actions.DesiredSize.Width + Gap(actions);
        LeastWidth = Math.Min(LeastTextWidth, text.DesiredSize.Width) + beside;
        _under = availableSize.Width < LeastWidth;
        text.Measure(availableSize.WithWidth(Math.Max(0, availableSize.Width - (_under ? side : beside))));
        if (!_under)
        {
            return new Size(text.DesiredSize.Width + beside,
                Math.Max(text.DesiredSize.Height, Math.Max(actions.DesiredSize.Height, close.DesiredSize.Height)));
        }

        actions.Measure(availableSize);
        return new Size(Math.Max(text.DesiredSize.Width + side, actions.DesiredSize.Width),
            FirstLine(text, close) + actions.DesiredSize.Height + Spacing);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children is not [var text, var actions, var close]) return finalSize;
        var height = _under ? FirstLine(text, close) : finalSize.Height;
        var right = finalSize.Width - close.DesiredSize.Width;
        Centre(close, right, close.DesiredSize.Width, height);
        right -= Gap(close);
        if (_under)
        {
            actions.Arrange(new Rect(0, height, finalSize.Width, actions.DesiredSize.Height));
        }
        else
        {
            right -= actions.DesiredSize.Width;
            Centre(actions, right, actions.DesiredSize.Width, height);
            right -= Gap(actions);
        }

        Centre(text, 0, Math.Max(0, right), height);
        return finalSize;
    }

    private static double FirstLine(Layoutable text, Layoutable close) =>
        Math.Max(text.DesiredSize.Height, close.DesiredSize.Height);

    // Whole pixels, so that texts of one height stand on one line.
    private static void Centre(Control child, double x, double width, double height) =>
        child.Arrange(new Rect(x, Math.Floor((height - child.DesiredSize.Height) / 2), width, child.DesiredSize.Height));

    private double Gap(Layoutable child) => child.DesiredSize.Width > 0 ? Spacing : 0;
}
