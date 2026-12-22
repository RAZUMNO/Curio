using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Curio.App.Views;

public partial class TagPanel : UserControl
{
    private const double WheelStep = 50;

    public TagPanel()
    {
        InitializeComponent();
        // A closed combo box steps its choice on the wheel: scrolling the panel must not rate the files.
        RatingPicker.AddHandler(PointerWheelChangedEvent, OnRatingWheel, RoutingStrategies.Tunnel);
    }

    private void OnRatingWheel(object? sender, PointerWheelEventArgs e)
    {
        if (RatingPicker.IsDropDownOpen) return;
        e.Handled = true;
        if (RatingPicker.FindAncestorOfType<ScrollViewer>() is { } scroll)
            scroll.Offset = scroll.Offset.WithY(Math.Max(0, scroll.Offset.Y - e.Delta.Y * WheelStep));
    }
}
