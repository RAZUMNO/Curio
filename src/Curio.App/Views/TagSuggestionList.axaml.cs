using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>The rows of an <see cref="ITagSuggestionList"/>; a click picks one.</summary>
public partial class TagSuggestionList : UserControl
{
    public TagSuggestionList()
    {
        InitializeComponent();
        Rows.Tapped += OnTapped;
    }

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is ITagSuggestionList list && (e.Source as Avalonia.Visual)?.FindAncestorOfType<ListBoxItem>(true) is { } item)
            list.Pick(Rows.IndexFromContainer(item));
    }
}
