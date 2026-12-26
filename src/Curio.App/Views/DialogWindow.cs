using Avalonia;
using Avalonia.Controls;
using Curio.App.Controls;

namespace Curio.App.Views;

/// <summary>
/// The frame of a dialog, drawn by the theme: the title and the window's buttons, the content, which scrolls when it is too
/// long, and the <see cref="Footer"/> with the buttons, which stays in sight. The button Enter would press is marked
/// (<see cref="EnterMark"/>), and the owner is dimmed while the dialog is open. A dialog is of a fixed size, as high as its
/// content, unless it sets <see cref="Window.CanResize"/>.
/// </summary>
public class DialogWindow : Window
{
    public static readonly StyledProperty<object?> FooterProperty =
        AvaloniaProperty.Register<DialogWindow, object?>(nameof(Footer));

    public DialogWindow()
    {
        CanResize = false;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ExtendClientAreaToDecorationsHint = true;
        WindowDecorations = WindowDecorations.BorderOnly;
        EnterMark.Attach(this, () => EnterWorks);
    }

    public object? Footer
    {
        get => GetValue(FooterProperty);
        set => SetValue(FooterProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(DialogWindow);

    /// <summary>Whether Enter does anything while no button has the focus (<see cref="EnterMark.Refresh"/>).</summary>
    protected virtual bool EnterWorks => true;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Veil.Cast(this);
    }

    protected override void OnClosed(EventArgs e)
    {
        Veil.Lift(this);
        base.OnClosed(e);
    }
}
