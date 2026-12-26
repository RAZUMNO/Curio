using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Curio.App.Resources;

namespace Curio.App.Controls;

/// <summary>
/// Minimize, maximize (or restore) and close of the window it stands in, for the header that takes the title bar's place.
/// Close goes through the window's closing, so what it asks is still asked.
/// </summary>
public partial class WindowButtons : UserControl
{
    private IDisposable? _state;

    public WindowButtons()
    {
        InitializeComponent();
        Show(WindowState.Normal);
    }

    /// <summary>False in a window that its owner waits for: minimized, it would leave the owner stuck.</summary>
    public bool CanMinimize
    {
        get => MinimizeButton.IsVisible;
        set => MinimizeButton.IsVisible = value;
    }

    private Window? Window => TopLevel.GetTopLevel(this) as Window;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _state = Window?.GetObservable(Avalonia.Controls.Window.WindowStateProperty).Subscribe(new StateObserver(this));
        // A window of a fixed size cannot be maximized.
        MaximizeButton.IsVisible = Window?.CanResize != false;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _state?.Dispose();
        _state = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void Show(WindowState state)
    {
        var maximized = state == WindowState.Maximized;
        var name = maximized ? Strings.WindowRestore : Strings.WindowMaximize;
        MaximizeIcon.IconKey = maximized ? "WindowRestoreGeometry" : "WindowMaximizeGeometry";
        ToolTip.SetTip(MaximizeButton, name);
        AutomationProperties.SetName(MaximizeButton, name);
    }

    private void OnMinimize(object? sender, RoutedEventArgs e)
    {
        if (Window is { } window) window.WindowState = WindowState.Minimized;
    }

    private void OnMaximize(object? sender, RoutedEventArgs e)
    {
        if (Window is { } window)
            window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Window?.Close();

    private sealed class StateObserver(WindowButtons owner) : IObserver<WindowState>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(WindowState value) => owner.Show(value);
    }
}
