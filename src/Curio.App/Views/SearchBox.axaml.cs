using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>The search box and its suggestions (<see cref="SearchBarViewModel"/>).</summary>
public partial class SearchBox : UserControl
{
    private SearchBarViewModel? _bar;

    public SearchBox()
    {
        InitializeComponent();
        SearchText.AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Tunnel);
        SearchText.GotFocus += (_, _) => (DataContext as SearchBarViewModel)?.Focus();
        SearchText.LostFocus += (_, _) => (DataContext as SearchBarViewModel)?.Blur();
    }

    /// <summary>The text field itself.</summary>
    public TextBox Field => SearchText;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Follow(DataContext as SearchBarViewModel);
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        Follow(null);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Follow(DataContext as SearchBarViewModel);
    }

    private void Follow(SearchBarViewModel? bar)
    {
        if (ReferenceEquals(_bar, bar)) return;
        if (_bar is not null) _bar.TextFocusRequested -= FocusText;
        _bar = bar;
        if (_bar is not null) _bar.TextFocusRequested += FocusText;
    }

    private void FocusText() => SearchText.Focus();

    // The keys of the tag box (spec §6.1), except that Enter without a pick searches.
    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not SearchBarViewModel bar || e.Key == Key.ImeProcessed) return;
        if (TagBox.IsComposing(SearchText))
        {
            e.Handled = e.Key is Key.Enter or Key.Escape;
            return;
        }

        if (e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Enter:
                bar.Enter();
                e.Handled = true;
                break;
            case Key.Down:
                e.Handled = bar.Next();
                break;
            case Key.Up:
                e.Handled = bar.Previous();
                break;
            case Key.Tab when bar.IsOpen && bar.SelectedIndex < 0:
                e.Handled = bar.Next();
                break;
            case Key.Escape:
                e.Handled = bar.Escape();
                break;
        }
    }
}
