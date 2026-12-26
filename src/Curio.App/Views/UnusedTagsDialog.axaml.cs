using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Curio.App.Controls;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>"Clear unused tags" (<c>ShowDialog&lt;bool&gt;</c>): Space ticks the row in the list; Enter answers no.</summary>
public partial class UnusedTagsDialog : DialogWindow
{
    private UnusedTagsViewModel? _vm;
    private bool _closing;

    public UnusedTagsDialog()
    {
        InitializeComponent();
        Enter.Attach(this, CancelButton);
        // Enter from the list reaches Cancel, which is the default (see OnListKey).
        EnterMark.SetPassesEnter(this, true);
        UnusedList.AddHandler(KeyDownEvent, OnListKey, RoutingStrategies.Tunnel);
        Opened += (_, _) => CancelButton.Focus();
    }

    internal EnterGuard Enter { get; } = new();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.Closed -= OnDone;
        _vm = DataContext as UnusedTagsViewModel;
        if (_vm is not null) _vm.Closed += OnDone;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        _closing = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _vm?.Cancel();
    }

    private void OnDone(bool delete)
    {
        if (!_closing) Close(delete);
    }

    // The list takes Enter for its selection, so it would never reach the default button: it answers no from here too.
    private void OnListKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _vm?.Cancel();
            return;
        }

        if (e.Key != Key.Space || UnusedList.SelectedItem is not UnusedTagViewModel item) return;
        item.IsTicked = !item.IsTicked;
        e.Handled = true;
    }

    private void OnDelete(object? sender, RoutedEventArgs e) => _vm?.Delete();

    private void OnCancel(object? sender, RoutedEventArgs e) => _vm?.Cancel();
}
