using System.Collections;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TagSystem.App.Controls;
using Xunit;

namespace TagSystem.App.Tests;

/// <summary>A ListBox configured like Task 8's <c>ListBox#FileGrid</c>.</summary>
internal sealed record FileGrid(Window Window, ListBox List, TextBox? SearchBox)
{
    public VirtualizingUniformGrid Panel => (VirtualizingUniformGrid)List.ItemsPanelRoot!;

    public ScrollViewer Scroll => List.GetVisualDescendants().OfType<ScrollViewer>().First();

    public Control? Focused => Window.FocusManager!.GetFocusedElement() as Control;

    public int FocusedIndex => Focused is { } focused ? List.IndexFromContainer(focused) : -1;

    public static FileGrid Show(IEnumerable source, bool withSearchBox = false, double width = 1280)
    {
        var list = new ListBox
        {
            ItemsSource = source,
            SelectionMode = SelectionMode.Multiple,
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingUniformGrid { ItemWidth = 168, ItemHeight = 168 }),
            ItemTemplate = GridHost.TileTemplate,
        };
        var searchBox = withSearchBox ? new TextBox() : null;
        var window = new Window
        {
            Width = width,
            Height = 800,
            Content = searchBox is null ? list : new DockPanel { Children = { searchBox, list } },
        };
        if (searchBox is not null)
        {
            DockPanel.SetDock(searchBox, Dock.Top);
        }

        window.Show();
        Dispatcher.UIThread.RunJobs();
        return new FileGrid(window, list, searchBox);
    }

    public static void AssertOnScreen(ScrollViewer scroll, Control tile)
    {
        var topLeft = tile.TranslatePoint(default, scroll);
        Assert.NotNull(topLeft);
        Assert.True(tile.IsEffectivelyVisible, "tile is hidden");
        Assert.InRange(topLeft.Value.Y, -0.5, scroll.Viewport.Height - tile.Bounds.Height + 0.5);
    }

    public Control FocusItem(int index)
    {
        var tile = List.ContainerFromIndex(index)!;
        tile.Focus(NavigationMethod.Directional);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(tile, Focused);
        return tile;
    }

    public void ScrollTo(double y)
    {
        Scroll.Offset = new Vector(0, y);
        Dispatcher.UIThread.RunJobs();
    }

    public void Press(Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Window.KeyPress(key, modifiers, physicalKey, null);
        Dispatcher.UIThread.RunJobs();
    }

    public void AssertFocusedTileIsOnScreen()
    {
        Assert.NotNull(Focused);
        AssertOnScreen(Scroll, Focused);
    }
}
