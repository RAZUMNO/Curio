using Avalonia.Controls;
using Avalonia.Interactivity;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>
/// The export window. Enter exports (not one that was pressed before the window opened), Escape cancels; a token button puts
/// its token where the caret is in the pattern.
/// </summary>
public partial class ExportDialog : DialogWindow
{
    private ExportViewModel? _vm;
    private bool _closing;

    public ExportDialog()
    {
        InitializeComponent();
        Enter.Attach(this, CancelButton);
        Opened += (_, _) => ChooseButton.Focus();
    }

    internal EnterGuard Enter { get; } = new();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.Closed -= OnDone;
        _vm = DataContext as ExportViewModel;
        if (_vm is not null) _vm.Closed += OnDone;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        // While the export is being started the dialog stays: what follows it is the user's news of it.
        if (_vm is { IsBusy: true, IsClosed: false }) e.Cancel = true;
        else _closing = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _vm?.Cancel();
    }

    private void OnDone()
    {
        if (!_closing) Close();
    }

    private void OnToken(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Content: string token }) return;
        PatternBox.SelectedText = token;
        PatternBox.Focus();
    }

    private void OnExport(object? sender, RoutedEventArgs e) => _ = _vm?.ExportAsync();

    private void OnCancel(object? sender, RoutedEventArgs e) => _vm?.Cancel();
}
