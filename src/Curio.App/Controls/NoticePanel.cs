using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Curio.App.Controls;

/// <summary>
/// The message and, behind it, the work in progress, in one line. The second child takes what it asks for up to half of
/// the width; the message wraps into the rest. A child that is not visible takes nothing.
/// </summary>
public sealed class NoticePanel : Panel
{
    public static readonly StyledProperty<double> SpacingProperty = StackPanel.SpacingProperty.AddOwner<NoticePanel>();

    static NoticePanel() => AffectsMeasure<NoticePanel>(SpacingProperty);

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children is not [var message, var work]) return default;
        work.Measure(availableSize.WithWidth(availableSize.Width / 2));
        var taken = Taken(work);
        message.Measure(availableSize.WithWidth(Math.Max(0, availableSize.Width - taken)));
        var width = message.DesiredSize.Width + taken - (message.DesiredSize.Width > 0 ? 0 : Gap(work));
        return new Size(width, Math.Max(message.DesiredSize.Height, work.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children is not [var message, var work]) return finalSize;
        var width = Math.Min(message.DesiredSize.Width, Math.Max(0, finalSize.Width - Taken(work)));
        message.Arrange(new Rect(0, 0, width, finalSize.Height));
        var at = width > 0 ? width + Gap(work) : 0;
        work.Arrange(new Rect(at, 0, Math.Min(work.DesiredSize.Width, Math.Max(0, finalSize.Width - at)), finalSize.Height));
        return finalSize;
    }

    private double Gap(Layoutable work) => work.DesiredSize.Width > 0 ? Spacing : 0;

    private double Taken(Layoutable work) => work.DesiredSize.Width + Gap(work);
}
