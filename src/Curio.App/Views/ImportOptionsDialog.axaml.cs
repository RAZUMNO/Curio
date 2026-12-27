using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Curio.App.Controls;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>
/// The import options window (<c>ShowDialog&lt;bool&gt;</c>, true for Import). Enter imports and Esc cancels wherever the
/// focus is; closing it any other way than Import cancels the scan.
/// </summary>
public partial class ImportOptionsDialog : DialogWindow
{
    private ImportOptionsViewModel? _watched;
    private bool _accepted;
    private bool _closed;

    internal EnterGuard Enter { get; } = new();

    public ImportOptionsDialog()
    {
        InitializeComponent();
        // Enter imports from the check boxes too, as the handler below does it.
        EnterMark.SetPassesEnter(this, true);
        // Tunnelling: the checkbox would otherwise take Enter and toggle what happens to the originals.
        Enter.Attach(this, CancelButton, OnDialogKeyDown);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _watched = DataContext as ImportOptionsViewModel;
        if (_watched is null) return;
        if (_watched.IsCancelled)
        {
            Close(false);
            return;
        }

        _watched.Cancelled += OnCancelled;
        // The first box, so that Tab has a place to start from. Enter imports from it and leaves it as it is.
        new[] { RecreateFoldersBox, PutIntoBox, DeleteOriginalsBox }.First(b => b.IsVisible).Focus();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        base.OnClosed(e);
        if (_watched is null) return;
        _watched.Cancelled -= OnCancelled;
        if (!_accepted) _watched.Cancel();
    }

    private void OnCancelled()
    {
        if (!_closed) Close(false);
    }

    private void OnDialogKeyDown(KeyEventArgs e)
    {
        if (e.Key != Key.Enter || ReferenceEquals(e.Source, CancelButton)) return;
        e.Handled = true;
        Accept();
    }

    private void OnImport(object? sender, RoutedEventArgs e) => Accept();

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);

    private void Accept()
    {
        if (_closed || DataContext is not ImportOptionsViewModel { CanImport: true }) return;
        _accepted = true;
        Close(true);
    }
}
