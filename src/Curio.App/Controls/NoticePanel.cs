using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Curio.App.Controls;

/// <summary>
/// The message and the work in progress. In one line the work takes up to half of the width, or what the message leaves,
/// and the message wraps into the rest; <see cref="Stacked"/>, the work has its own line under the message. A child that
/// is not visible takes nothing.
/// </summary>
public sealed class NoticePanel : Panel
{
    public static readonly StyledProperty<double> SpacingProperty = StackPanel.SpacingProperty.AddOwner<NoticePanel>();
    public static readonly StyledProperty<double> LineSpacingProperty =
        AvaloniaProperty.Register<NoticePanel, double>(nameof(LineSpacing));
    public static readonly StyledProperty<bool> StackedProperty = AvaloniaProperty.Register<NoticePanel, bool>(nameof(Stacked));

    private double _work;       // what the work would take with all the room

    static NoticePanel() => AffectsMeasure<NoticePanel>(SpacingProperty, LineSpacingProperty, StackedProperty);

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    public double LineSpacing
    {
        get => GetValue(LineSpacingProperty);
        set => SetValue(LineSpacingProperty, value);
    }

    public bool Stacked
    {
        get => GetValue(StackedProperty);
        set => SetValue(StackedProperty, value);
    }

    /// <summary>
    /// Whether one line of this width leaves the message its least room (<see cref="MessageStrip.LeastWidth"/>), from the
    /// last measure, in either shape.
    /// </summary>
    internal bool Fits(double width)
    {
        if (Children is not [MessageStrip message, _] || message.LeastWidth <= 0) return true;
        var work = _work > 0 ? Math.Min(_work, width / 2) + Spacing : 0;
        return message.LeastWidth + work <= width;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children is not [var message, var work]) return default;
        work.Measure(Size.Infinity);
        _work = work.DesiredSize.Width;
        // Without a limit first: how much of the width the message wants.
        message.Measure(Size.Infinity);
        var wanted = message.DesiredSize.Width;
        if (Stacked)
        {
            message.Measure(availableSize);
            work.Measure(availableSize);
            return new Size(Math.Max(message.DesiredSize.Width, work.DesiredSize.Width),
                message.DesiredSize.Height + LineGap(message, work) + work.DesiredSize.Height);
        }

        work.Measure(availableSize.WithWidth(Math.Max(availableSize.Width / 2, availableSize.Width - wanted - Spacing)));
        var taken = Taken(work);
        message.Measure(availableSize.WithWidth(Math.Max(0, availableSize.Width - taken)));
        var width = message.DesiredSize.Width + taken - (message.DesiredSize.Width > 0 ? 0 : Gap(work));
        return new Size(width, Math.Max(message.DesiredSize.Height, work.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children is not [var message, var work]) return finalSize;
        if (Stacked)
        {
            message.Arrange(new Rect(message.DesiredSize));
            var below = message.DesiredSize.Height + LineGap(message, work);
            work.Arrange(new Rect(new Point(0, below), work.DesiredSize));
            return finalSize;
        }

        var width = Math.Min(message.DesiredSize.Width, Math.Max(0, finalSize.Width - Taken(work)));
        message.Arrange(new Rect(0, 0, width, finalSize.Height));
        var at = width > 0 ? width + Gap(work) : 0;
        work.Arrange(new Rect(at, 0, Math.Min(work.DesiredSize.Width, Math.Max(0, finalSize.Width - at)), finalSize.Height));
        return finalSize;
    }

    private double Gap(Layoutable work) => work.DesiredSize.Width > 0 ? Spacing : 0;

    private double Taken(Layoutable work) => work.DesiredSize.Width + Gap(work);

    private double LineGap(Layoutable message, Layoutable work) =>
        message.DesiredSize.Height > 0 && work.DesiredSize.Height > 0 ? LineSpacing : 0;
}
