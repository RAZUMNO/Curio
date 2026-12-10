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
            Padding = new Thickness(8, 0, 8, 8),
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

    /// <summary>
    /// Resizes the window the way dragging its edge does: through the platform window, so
    /// measure and arrange see the new size in the same layout pass (setting Window.Width
    /// measures at the new width but arranges at the old one until the platform resize
    /// arrives). Avalonia keeps the platform Resize out of reach of app code, and headless
    /// offers no resize helper, so the test calls the headless window's method by name.
    /// The layout runs on the next <see cref="Dispatcher.RunJobs()"/>.
    /// </summary>
    /// <param name="height">The new client height; the current one when null.</param>
    public void ResizeLikeUser(double width, double? height = null)
    {
        var impl = Window.PlatformImpl!;
        var resize = impl.GetType().GetMethods().Single(method => method.Name == "Resize" && method.GetParameters().Length == 2);
        resize.Invoke(impl, [new Size(width, height ?? Window.ClientSize.Height), WindowResizeReason.User]);
    }

    /// <summary>
    /// Runs <paramref name="check"/> each time Avalonia has handled a platform resize: right
    /// after its synchronous layout pass, before any work it queued. During an edge drag on
    /// Windows that is when WM_PAINT renders (without running queued layout), so the arranged
    /// positions seen by <paramref name="check"/> are what the user sees on screen.
    /// </summary>
    public void CheckEachPaintedResize(Action check)
    {
        var impl = Window.PlatformImpl!;
        var property = impl.GetType().GetProperty("Resized", typeof(Action<Size, WindowResizeReason>))!;
        var resized = (Action<Size, WindowResizeReason>?)property.GetValue(impl);
        Assert.NotNull(resized);
        property.SetValue(impl, new Action<Size, WindowResizeReason>((size, reason) =>
        {
            resized(size, reason);
            check();
        }));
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
