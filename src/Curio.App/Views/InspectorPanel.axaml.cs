using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Curio.App.Views;

public partial class InspectorPanel : UserControl
{
    private const double WheelStep = 50;

    public InspectorPanel()
    {
        InitializeComponent();
        // A closed combo box steps its choice on the wheel: scrolling the panel must not rate the files.
        RatingPicker.AddHandler(PointerWheelChangedEvent, OnRatingWheel, RoutingStrategies.Tunnel);
    }

    private void OnRatingWheel(object? sender, PointerWheelEventArgs e)
    {
        if (RatingPicker.IsDropDownOpen) return;
        e.Handled = true;
        InfoScroll.Offset = InfoScroll.Offset.WithY(Math.Max(0, InfoScroll.Offset.Y - e.Delta.Y * WheelStep));
    }
}
