using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>
/// The "Add to folder" window (<c>ShowDialog&lt;bool&gt;</c>). The keys stay in the box: Up and Down move in the list, Enter
/// adds, Escape leaves. A tap on a row adds to it.
/// </summary>
public partial class FolderPickerDialog : DialogWindow
{
    private FolderPickerViewModel? _vm;
    private bool _closing;

    internal EnterGuard Enter { get; } = new();

    public FolderPickerDialog()
    {
        InitializeComponent();
        Enter.Attach(this, CancelButton);
        FolderBox.AddHandler(KeyDownEvent, OnBoxKey, RoutingStrategies.Tunnel);
        PickerList.AddHandler(TappedEvent, OnTapped);
        Opened += (_, _) => FolderBox.Focus();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null)
        {
            _vm.Closed -= OnDone;
            _vm.PropertyChanged -= OnChanged;
        }

        _vm = DataContext as FolderPickerViewModel;
        if (_vm is null) return;
        _vm.Closed += OnDone;
        _vm.PropertyChanged += OnChanged;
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

    private void OnDone(bool chosen)
    {
        if (!_closing) Close(chosen);
    }

    private void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FolderPickerViewModel.SelectedIndex) && _vm is { SelectedIndex: >= 0 and var index })
            PickerList.ScrollIntoView(index);
    }

    private void OnBoxKey(object? sender, KeyEventArgs e)
    {
        if (_vm is null || e.Key == Key.ImeProcessed || TagBox.IsComposing(FolderBox)) return;
        switch (e.Key)
        {
            case Key.Enter:
                _vm.Choose();
                break;
            case Key.Down:
                _vm.Move(1);
                break;
            case Key.Up:
                _vm.Move(-1);
                break;
            case Key.Escape:
                _vm.Cancel();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (_vm is null || (e.Source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { } item) return;
        _vm.SelectedIndex = PickerList.IndexFromContainer(item);
        _vm.Choose();
    }

    private void OnAdd(object? sender, RoutedEventArgs e) => _vm?.Choose();

    private void OnCancel(object? sender, RoutedEventArgs e) => _vm?.Cancel();
}
