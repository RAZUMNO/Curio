using Avalonia;
using Avalonia.Controls;

namespace Curio.App.Views;

/// <summary>The toast host: bottom-right, one toast at a time (Task 12).</summary>
public partial class ToastHost : UserControl
{
    public ToastHost() => InitializeComponent();

    /// <summary>The toasts to show. A toast never takes the keyboard focus.</summary>
    public static readonly StyledProperty<Curio.App.ViewModels.ToastHostViewModel?> ToastsProperty =
        AvaloniaProperty.Register<ToastHost, Curio.App.ViewModels.ToastHostViewModel?>(nameof(Toasts));

    public Curio.App.ViewModels.ToastHostViewModel? Toasts
    {
        get => GetValue(ToastsProperty);
        set => SetValue(ToastsProperty, value);
    }
}