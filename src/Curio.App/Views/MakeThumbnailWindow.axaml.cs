using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Curio.App.Controls;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>
/// "Make a thumbnail". The arrow keys move by a second (a tenth with Shift) or a frame, Enter uses the frame, Esc closes.
/// It closes when the view-model says so (the change is made, or the library is closing).
/// </summary>
public partial class MakeThumbnailWindow : Window
{
    private MakeThumbnailViewModel? _watched;

    public MakeThumbnailWindow()
    {
        WindowFrame.Attach(this);
        InitializeComponent();
        EnterMark.Attach(this);
        CloseButton.Click += (_, _) => Close();
        // Before the slider's own keys, whose step is not ours.
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Veil.Cast(this);
        _watched = DataContext as MakeThumbnailViewModel;
        if (_watched is not null) _watched.CloseRequested += Close;
        PositionSlider.Focus(NavigationMethod.Tab);
    }

    protected override void OnClosed(EventArgs e)
    {
        Veil.Lift(this);
        base.OnClosed(e);
        if (_watched is not null) _watched.CloseRequested -= Close;
        Picture.Source = null;
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        var direction = e.Key switch
        {
            Key.Left or Key.Down => -1,
            Key.Right or Key.Up => 1,
            _ => 0,
        };
        if (direction == 0 || (e.KeyModifiers & ~KeyModifiers.Shift) != 0 || _watched is not { } vm) return;
        e.Handled = true;
        vm.Step(direction, fine: (e.KeyModifiers & KeyModifiers.Shift) != 0);
    }
}
