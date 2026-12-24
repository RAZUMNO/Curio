using Avalonia;
using Avalonia.Controls;

namespace Curio.App.Controls;

/// <summary>
/// The title row's line. Its children, in order: the parents, the name, what never shrinks behind the name (number, link),
/// the folder's controls (also whole), the slot of the message and the buttons at the right end. When the room runs out
/// the message gets less, then the parents, then the name, down to their least widths; only then the buttons go to lines of
/// their own below, so that none leaves the window.
/// </summary>
public sealed class TitlePanel : Panel
{
    public static readonly StyledProperty<double> LineProperty = AvaloniaProperty.Register<TitlePanel, double>(nameof(Line));
    public static readonly StyledProperty<double> GapProperty = AvaloniaProperty.Register<TitlePanel, double>(nameof(Gap));
    public static readonly StyledProperty<double> NameGapProperty = AvaloniaProperty.Register<TitlePanel, double>(nameof(NameGap));
    public static readonly StyledProperty<double> NameMinWidthProperty =
        AvaloniaProperty.Register<TitlePanel, double>(nameof(NameMinWidth));
    public static readonly StyledProperty<double> ParentsMinWidthProperty =
        AvaloniaProperty.Register<TitlePanel, double>(nameof(ParentsMinWidth));

    static TitlePanel() =>
        AffectsMeasure<TitlePanel>(LineProperty, GapProperty, NameGapProperty, NameMinWidthProperty, ParentsMinWidthProperty);

    /// <summary>The height of the row's line.</summary>
    public double Line { get => GetValue(LineProperty); set => SetValue(LineProperty, value); }

    /// <summary>Between the groups.</summary>
    public double Gap { get => GetValue(GapProperty); set => SetValue(GapProperty, value); }

    /// <summary>Between the parents and the name.</summary>
    public double NameGap { get => GetValue(NameGapProperty); set => SetValue(NameGapProperty, value); }

    public double NameMinWidth { get => GetValue(NameMinWidthProperty); set => SetValue(NameMinWidthProperty, value); }

    public double ParentsMinWidth { get => GetValue(ParentsMinWidthProperty); set => SetValue(ParentsMinWidthProperty, value); }

    private double _parents, _name;
    private bool _wrapped;

    private (Control Parents, Control Name, Control Facts, Control Folder, Control Notice, Control Buttons) Parts =>
        (Children[0], Children[1], Children[2], Children[3], Children[4], Children[5]);

    // A group that takes no width takes no gap either.
    private double With(double width) => width > 0 ? width + Gap : 0;

    protected override Size MeasureOverride(Size availableSize)
    {
        var (parents, name, facts, folder, notice, buttons) = Parts;
        var all = new Size(double.PositiveInfinity, Line);
        foreach (var child in (Control[])[parents, name, facts, folder, buttons]) child.Measure(all);
        var width = availableSize.Width;
        var whole = parents.DesiredSize.Width;
        var named = name.DesiredSize.Width;
        var least = whole > 0 ? Math.Min(whole, ParentsMinWidth) + NameGap : 0;
        var rest = With(facts.DesiredSize.Width) + With(folder.DesiredSize.Width);
        var room = width - rest - With(buttons.DesiredSize.Width);
        _wrapped = buttons.DesiredSize.Width > 0 && room < least + Math.Min(named, NameMinWidth);
        if (_wrapped) room = width - rest;

        _name = Math.Min(named, Math.Max(0, room - least));
        _parents = whole > 0 ? Math.Min(whole, Math.Max(0, room - _name - NameGap)) : 0;
        parents.Measure(new Size(_parents, Line));
        name.Measure(new Size(_name, Line));
        if (_wrapped) buttons.Measure(new Size(width, double.PositiveInfinity));
        notice.Measure(new Size(NoticeWidth(width), Line));

        var height = _wrapped ? Line + buttons.DesiredSize.Height + NameGap : Line;
        var wanted = (whole > 0 ? _parents + NameGap : 0) + _name + rest + With(buttons.DesiredSize.Width);
        return new Size(double.IsInfinity(width) ? wanted : width, height);
    }

    // What the names, the number and the folder's controls take from the left.
    private double Start() =>
        (_parents > 0 ? _parents + NameGap : 0) + _name + With(Children[2].DesiredSize.Width) + With(Children[3].DesiredSize.Width);

    private double NoticeWidth(double width) =>
        double.IsInfinity(width) ? width
            : Math.Max(0, width - Start() - Gap - (_wrapped ? 0 : With(Children[5].DesiredSize.Width)));

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (parents, name, facts, folder, notice, buttons) = Parts;
        var x = 0.0;
        Put(parents, _parents, _parents > 0 ? NameGap : 0);
        Put(name, _name, 0);
        x += facts.DesiredSize.Width > 0 ? Gap : 0;
        Put(facts, facts.DesiredSize.Width, 0);
        x += folder.DesiredSize.Width > 0 ? Gap : 0;
        Put(folder, folder.DesiredSize.Width, 0);
        notice.Arrange(new Rect(x + Gap, 0, NoticeWidth(finalSize.Width), Line));
        if (_wrapped) buttons.Arrange(new Rect(0, Line, finalSize.Width, buttons.DesiredSize.Height));
        else
        {
            var width = buttons.DesiredSize.Width;
            buttons.Arrange(new Rect(finalSize.Width - width, 0, width, Line));
        }

        return finalSize;

        void Put(Control child, double width, double after)
        {
            child.Arrange(new Rect(x, 0, width, Line));
            x += width + after;
        }
    }
}
