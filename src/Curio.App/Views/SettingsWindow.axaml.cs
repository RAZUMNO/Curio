using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>
/// The settings window. Enter saves (on a button it presses that button), Esc and Cancel close; closing with unsaved
/// changes asks first, and any close that did not save puts light or dark back. It closes when the view-model says so
/// (saved, or the library is closing). It shrinks to fit a small owner.
/// </summary>
public partial class SettingsWindow : DialogWindow
{
    private SettingsViewModel? _watched;
    private bool _approved;
    private bool _asking;

    internal EnterGuard Enter { get; } = new();

    public SettingsWindow()
    {
        InitializeComponent();
        Enter.Attach(this, CancelButton, OnDialogKeyDown);
    }

    // With the list open, Enter picks from it.
    protected override bool EnterWorks => Sections is not { IsDropDownOpen: true };

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (Owner is Window owner) FitInto(owner);
        _watched = DataContext as SettingsViewModel;
        if (_watched is not null)
        {
            _watched.CloseRequested += OnCloseRequested;
            _watched.FieldRefused += Sections.ShowField;
        }

        Sections.FocusList();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        // The app or the main window closing is not held up by unsaved settings: the library's close comes first.
        if (e.Cancel || _approved || e.CloseReason != WindowCloseReason.WindowClosing) return;
        if (_watched is not { IsDirty: true }) return;
        e.Cancel = true;
        _ = AskAsync(_watched);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (_watched is null) return;
        _watched.CloseRequested -= OnCloseRequested;
        _watched.FieldRefused -= Sections.ShowField;
        _watched.LeaveAppearance();
    }

    // Kept inside the owner, and in its middle: the list and the buttons stay in sight, the section scrolls.
    private void FitInto(Window owner)
    {
        var margin = this.FindResource("Space4") as double? ?? 0;
        var room = owner.ClientSize;
        var size = new Size(Math.Min(Width, room.Width - margin), Math.Min(Height, room.Height - margin));
        if (size == new Size(Width, Height)) return;
        (MinWidth, MinHeight) = (Math.Min(MinWidth, size.Width), Math.Min(MinHeight, size.Height));
        (Width, Height) = (size.Width, size.Height);
        Position = owner.Position + PixelPoint.FromPoint(
            new Point((room.Width - size.Width) / 2, (room.Height - size.Height) / 2), owner.DesktopScaling);
    }

    private async Task AskAsync(SettingsViewModel vm)
    {
        if (_asking) return;
        _asking = true;
        try
        {
            if (!await vm.CanCloseAsync()) return;
            _approved = true;
            Close();
        }
        finally
        {
            _asking = false;
        }
    }

    private void OnCloseRequested()
    {
        _approved = true;
        Close();
    }

    private void OnDialogKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !Sections.IsDropDownOpen)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && !Sections.IsDropDownOpen && (e.Source is not Button || e.Source is CheckBox))
        {
            e.Handled = true;
            if (_watched is { } vm && vm.SaveCommand.CanExecute(null)) vm.SaveCommand.Execute(null);
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
