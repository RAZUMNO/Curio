using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>The Review tab. Enter or a double-click on an item compares it; the peek opens over the window.</summary>
public partial class ImportReviewPanel : UserControl
{
    private ImportReviewViewModel? _vm;
    private bool _attached;

    public ImportReviewPanel()
    {
        InitializeComponent();
        ReviewList.DoubleTapped += (_, _) => Compare();
        ReviewList.SelectionChanged += (_, _) => Dispatcher.UIThread.Post(ShowSelected, DispatcherPriority.Loaded);
        // Before the list's own handling, which takes Enter for the selection and leaves nothing to hear.
        ReviewList.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            Compare();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        Follow();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        Follow();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Follow();
    }

    private void Follow()
    {
        var vm = _attached ? DataContext as ImportReviewViewModel : null;
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm is not null)
        {
            _vm.PeekRequested -= Show;
            _vm.Comparing = false;
        }

        _vm = vm;
        if (_vm is not null)
        {
            _vm.PeekRequested += Show;
            _vm.Comparing = true;
        }
    }

    // The comparison makes the selected row grow, perhaps below the fold. A row taller than the list shows its top.
    private void ShowSelected()
    {
        if (_vm is not { Selection.Count: 1 } vm || ReviewList.ContainerFromIndex(vm.Selection.SelectedIndex) is not { } row) return;
        row.BringIntoView(new Rect(0, 0, row.Bounds.Width, Math.Min(row.Bounds.Height, ReviewList.Bounds.Height)));
    }

    private void Compare()
    {
        if (_vm is { } vm && vm.PeekCommand.CanExecute(null)) vm.PeekCommand.Execute(null);
    }

    private void Show(ReviewPeekViewModel peek)
    {
        if (TopLevel.GetTopLevel(this) is Window owner) _ = new ReviewPeekWindow { DataContext = peek }.ShowDialog(owner);
    }
}
