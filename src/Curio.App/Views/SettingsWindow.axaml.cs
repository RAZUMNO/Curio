using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>
/// The settings window. Enter saves (on a button it presses that button), Esc and Cancel close; closing with unsaved
/// changes asks first. It closes when the view-model says so (saved, or the library is closing).
/// </summary>
public partial class SettingsWindow : Window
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

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _watched = DataContext as SettingsViewModel;
        if (_watched is not null) _watched.CloseRequested += OnCloseRequested;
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
        if (_watched is not null) _watched.CloseRequested -= OnCloseRequested;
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
        if (e.Key == Key.Escape && !PlayBox.IsDropDownOpen)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && !PlayBox.IsDropDownOpen && (e.Source is not Button || e.Source is CheckBox))
        {
            e.Handled = true;
            if (_watched is { } vm && vm.SaveCommand.CanExecute(null)) vm.SaveCommand.Execute(null);
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
