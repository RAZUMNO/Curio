using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Curio.App.ViewModels;

namespace Curio.App.Views;

public partial class SearchBar : UserControl
{
    public SearchBar()
    {
        InitializeComponent();
        SearchText.AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Tunnel);
        SearchText.GotFocus += (_, _) => (DataContext as SearchBarViewModel)?.Focus();
        SearchText.LostFocus += (_, _) => (DataContext as SearchBarViewModel)?.Blur();
        // A fix takes the chip away: the caret goes back to the text rather than nowhere.
        AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button button && button.Classes.Contains("fix")) Dispatcher.UIThread.Post(() => SearchText.Focus());
        });
    }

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
