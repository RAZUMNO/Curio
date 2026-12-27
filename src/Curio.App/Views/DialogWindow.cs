using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using Curio.App.Controls;

namespace Curio.App.Views;

/// <summary>
/// The frame of a dialog, drawn by the theme: the title and the window's buttons, the content, which scrolls when it is too
/// long, and the <see cref="Footer"/> with the buttons, which stays in sight; from a button the arrow, page, Home and End
/// keys scroll the content. The button Enter would press is marked
/// (<see cref="EnterMark"/>), and the owner is dimmed while the dialog is open. A dialog is of a fixed size, as high as its
/// content, unless it sets <see cref="Window.CanResize"/>.
/// </summary>
public class DialogWindow : Window
{
    public static readonly StyledProperty<object?> FooterProperty =
        AvaloniaProperty.Register<DialogWindow, object?>(nameof(Footer));

    public DialogWindow()
    {
        WindowFrame.Attach(this);
        CanResize = false;
        CanMinimize = false;   // modal
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ExtendClientAreaToDecorationsHint = true;
        WindowDecorations = WindowDecorations.BorderOnly;
        EnterMark.Attach(this, () => EnterWorks);
    }

    private ScrollViewer? _body;
    private ContentPresenter? _foot;

    public object? Footer
    {
        get => GetValue(FooterProperty);
        set => SetValue(FooterProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(DialogWindow);

    /// <summary>Whether Enter does anything while no button has the focus (<see cref="EnterMark.Refresh"/>).</summary>
    protected virtual bool EnterWorks => true;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _body = e.NameScope.Find<ScrollViewer>("Body");
        _foot = e.NameScope.Find<ContentPresenter>("Foot");
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.KeyModifiers == KeyModifiers.None && AtTheButtons(e.Source)) e.Handled = Scroll(e.Key);
    }

    // On a button of the footer, or nowhere yet: a control of the content keeps its keys.
    private bool AtTheButtons(object? source) =>
        ReferenceEquals(source, this) || (source is Button button && _foot?.IsVisualAncestorOf(button) == true);

    private bool Scroll(Key key)
    {
        if (_body is not { } body || body.Extent.Height <= body.Viewport.Height) return false;
        switch (key)
        {
            case Key.Up: body.LineUp(); break;
            case Key.Down: body.LineDown(); break;
            case Key.PageUp: body.PageUp(); break;
            case Key.PageDown: body.PageDown(); break;
            case Key.Home: body.ScrollToHome(); break;
            case Key.End: body.ScrollToEnd(); break;
            default: return false;
        }

        return true;
    }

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
