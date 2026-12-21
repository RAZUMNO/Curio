using Avalonia;
using Avalonia.Controls;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>The toast host: bottom-right, one toast at a time (Task 12).</summary>
public partial class ToastHost : UserControl
{
    public ToastHost() => InitializeComponent();

    /// <summary>The toasts to show. A toast never takes the keyboard focus.</summary>
    public static readonly StyledProperty<ToastHostViewModel?> ToastsProperty =
        AvaloniaProperty.Register<ToastHost, ToastHostViewModel?>(nameof(Toasts));

    public ToastHostViewModel? Toasts
    {
        get => GetValue(ToastsProperty);
        set => SetValue(ToastsProperty, value);
    }

    /// <summary>
    /// The host view-model becomes this control's data context. The window's context is the shell, so without this every
    /// binding inside the toast host would fail: the empty toast border would stay on screen and a real toast's text would
    /// never show.
    /// </summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ToastsProperty) DataContext = change.NewValue as ToastHostViewModel;
    }
}
