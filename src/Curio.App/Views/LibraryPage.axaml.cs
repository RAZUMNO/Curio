using Avalonia.Controls;
using Curio.App.ViewModels;

namespace Curio.App.Views;

public partial class LibraryPage : UserControl
{
    public LibraryPage()
    {
        InitializeComponent();
        // The delayed maintenance (backup, check, trash purge) starts after the first grid paint, never before it.
        FileGrid.LayoutUpdated += OnGridLayoutUpdated;
    }

    private void OnGridLayoutUpdated(object? sender, EventArgs e)
    {
        if (DataContext is not LibraryPageViewModel page || page.FirstPaint is not { } firstPaint) return;
        FileGrid.LayoutUpdated -= OnGridLayoutUpdated;
        firstPaint();
    }
}
