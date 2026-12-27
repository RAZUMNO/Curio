using Avalonia;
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
        Opened += (_, _) => FocusNext();
    }

    internal EnterGuard Enter { get; } = new();

    // What is left to do: choose a folder, or, with one chosen, export. The export button can be used only once the
    // first names are read; it takes the focus then, unless the user has put it somewhere.
    private void FocusNext()
    {
        if (_vm is not { Target.Length: > 0 })
        {
            ChooseButton.Focus();
        }
        else if (!ExportButton.Focus())
        {
            ExportButton.PropertyChanged += OnExportButtonChanged;
        }
    }

    private void OnExportButtonChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsEffectivelyEnabledProperty || !ExportButton.IsEffectivelyEnabled) return;
        ExportButton.PropertyChanged -= OnExportButtonChanged;
        if (FocusManager?.GetFocusedElement() is null or ExportDialog) ExportButton.Focus();
    }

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
