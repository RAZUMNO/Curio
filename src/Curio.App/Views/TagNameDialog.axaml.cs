using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>
/// The rename, synonym and parent window (<c>ShowDialog&lt;bool&gt;</c>). The name box keeps the focus: Down, Up and Tab move
/// in the suggestions, Enter writes a picked one into the box or confirms, but never a merge. It cannot be closed while the
/// change is made; while it still waits for another one, closing stops it.
/// </summary>
public partial class TagNameDialog : Window
{
    private TagNameDialogViewModel? _vm;
    private bool _closing;

    public TagNameDialog()
    {
        InitializeComponent();
        Enter.Attach(this, CancelButton);
        TagNameBox.AddHandler(KeyDownEvent, OnNameKey, RoutingStrategies.Tunnel);
        Opened += (_, _) => FocusName();
    }

    internal EnterGuard Enter { get; } = new();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null)
        {
            _vm.Closed -= OnDone;
            _vm.PropertyChanged -= OnChanged;
        }

        _vm = DataContext as TagNameDialogViewModel;
        if (_vm is null) return;
        _vm.Closed += OnDone;
        _vm.PropertyChanged += OnChanged;
    }

    // A pressed button was disabled while the change was made: a refused one leaves the keys in the name box.
    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TagNameDialogViewModel.IsBusy) && _vm is { IsBusy: false, IsClosed: false }
            && FocusManager?.GetFocusedElement() is null)
        {
            Dispatcher.UIThread.Post(() => TagNameBox.Focus());
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_vm is { CanCancel: false, IsClosed: false }) e.Cancel = true;
        else _closing = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _vm?.Dismiss();
    }

    private void OnDone(bool done)
    {
        if (!_closing) Close(done);
    }

    // The part a rename usually changes is selected: the name, not its group.
    private void FocusName()
    {
        TagNameBox.Focus();
        var text = TagNameBox.Text ?? "";
        var colon = _vm?.Tag.Ref.Group.Length > 0 ? text.IndexOf(':', StringComparison.Ordinal) : -1;
        TagNameBox.SelectionStart = colon + 1;
        TagNameBox.SelectionEnd = text.Length;
    }

    private void OnNameKey(object? sender, KeyEventArgs e)
    {
        if (_vm is null || e.Key == Key.ImeProcessed) return;
        if (TagBox.IsComposing(TagNameBox))
        {
            e.Handled = e.Key is Key.Enter or Key.Escape;
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = _vm.ConfirmAsync(byEnter: true);
            return;
        }

        if (e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Down:
                e.Handled = _vm.Next();
                break;
            case Key.Up:
                e.Handled = _vm.Previous();
                break;
            // Not while the text names a merge: Tab is the way to its button.
            case Key.Tab when !_vm.IsMerge && _vm.SelectedIndex < 0 && _vm.Suggestions.Count > 0:
                e.Handled = _vm.Next();
                break;
            case Key.Escape when _vm.SelectedIndex >= 0:
                _vm.SelectedIndex = -1;
                e.Handled = true;
                break;
        }
    }

    private void OnConfirm(object? sender, RoutedEventArgs e) => _ = _vm?.ConfirmAsync(byEnter: false);

    private void OnCancel(object? sender, RoutedEventArgs e) => _vm?.Cancel();
}
