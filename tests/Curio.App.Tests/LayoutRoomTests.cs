using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Themes;
using Curio.App.Themes.Curio;
using Curio.App.Views;

namespace Curio.App.Tests;

/// <summary>The dragged columns: the person's widths are kept, and nothing is ever pushed out of the window.</summary>
public class LayoutRoomTests
{
    private static LibraryPage Page(FolderFixture f) => (LibraryPage)f.Window.Content!;

    private static Grid Columns(FolderFixture f) => Page(f).FindControl<Grid>("LayoutGrid")!;

    private static double Width(FolderFixture f, int column) => Columns(f).ColumnDefinitions[column].ActualWidth;

    private static void Settle(FolderFixture f)
    {
        for (var i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
            f.Window.UpdateLayout();
        }
    }

    /// <summary>Drags the splitter of <paramref name="column"/> (1 or 3) as far as it goes towards <paramref name="x"/>.</summary>
    private static void Drag(FolderFixture f, int column, double x)
    {
        var splitter = Columns(f).Children.OfType<GridSplitter>().Single(s => Grid.GetColumn(s) == column);
        var from = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2), f.Window)!.Value;
        f.Window.MouseDown(from, MouseButton.Left);
        for (var step = 1; step <= 10; step++)
        {
            f.Window.MouseMove(new Point(from.X + (x - from.X) * step / 10, from.Y), RawInputModifiers.LeftMouseButton);
            Settle(f);
        }

        f.Window.MouseUp(new Point(x, from.Y), MouseButton.Left);
        Settle(f);
    }

    private static async Task ResizeAsync(FolderFixture f, int width, int height)
    {
        f.Window.Width = width;
        f.Window.Height = height;
        await f.UntilAsync(() => Math.Abs(Page(f).Bounds.Width - width) < 1, "the new size");
        Settle(f);
    }

    private static void NothingLeaves(FolderFixture f, string where)
    {
        var header = f.Window.GetVisualDescendants().OfType<CurioHeader>().Single();
        var parts = header.GetVisualDescendants().OfType<Control>().Where(c => c is Button or TextBox)
            .Concat(f.Window.GetVisualDescendants().OfType<Control>().Where(c => c.Name is "Inspector" or "TitleRow"))
            .Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0).ToList();
        Assert.NotEmpty(parts);
        foreach (var part in parts)
        {
            var left = part.TranslatePoint(default, f.Window)!.Value.X;
            var right = left + part.Bounds.Width;
            Assert.True(left >= -0.5 && right <= f.Window.Bounds.Width + 0.5,
                $"{where}: {part.GetType().Name} {part.Name} spans {left:F0}..{right:F0} of {f.Window.Bounds.Width:F0}");
        }
    }

    // Each theme says how wide the side panes are; a width the person dragged is theirs.
    [AvaloniaFact]
    public async Task The_side_panes_are_as_wide_as_the_theme_says_until_one_is_dragged()
    {
        try
        {
            await using var f = await FolderFixture.OpenAsync(3, width: 1440, height: 900);
            Settle(f);
            Assert.Equal((220, 316), (Width(f, 0), Width(f, 4)));

            App.Themes.Apply("endfield", ThemeMode.Dark);
            Settle(f);
            Assert.Equal((240, 336), (Width(f, 0), Width(f, 4)));

            Drag(f, 1, 300);
            var chosen = Width(f, 0);
            Assert.InRange(chosen, 280, 320);
            App.Themes.Apply("silver-palace", ThemeMode.Dark);
            Settle(f);
            Assert.Equal((chosen, 316), (Width(f, 0), Width(f, 4)));

            // The right side over the grid of a narrow window has the theme's width too.
            await ResizeAsync(f, 960, 640);
            App.Themes.Apply("endfield", ThemeMode.Dark);
            Settle(f);
            Assert.Equal(336, Page(f).FindControl<Border>("Inspector")!.Width);
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    [AvaloniaTheory]
    [InlineData(900, 560)]
    [InlineData(1040, 600)]
    [InlineData(1200, 720)]
    [InlineData(1440, 900)]
    public async Task Nothing_leaves_the_window_wherever_a_splitter_is(int width, int height)
    {
        await using var f = await FolderFixture.OpenAsync(3, width: width, height: height);
        Settle(f);

        Drag(f, 1, width);
        NothingLeaves(f, "sidebar dragged right");
        var edge = Width(f, 0);
        Drag(f, 1, 0);
        NothingLeaves(f, "sidebar dragged left");
        if (width >= 1040)
        {
            Drag(f, 3, 0);
            NothingLeaves(f, "right side dragged left");
            Drag(f, 1, width);
            NothingLeaves(f, "both dragged inwards");
        }

        Assert.True(edge > 220, $"the sidebar could not be widened: {edge}");
    }

    [AvaloniaTheory]
    [InlineData(900, 560)]
    [InlineData(1440, 900)]
    public async Task The_sidebar_cannot_be_dragged_away(int width, int height)
    {
        await using var f = await FolderFixture.OpenAsync(3, width: width, height: height);
        Settle(f);

        Drag(f, 1, 0);
        Assert.Equal(160, Width(f, 0), 0.5);
        NothingLeaves(f, "sidebar at its least width");

        await ResizeAsync(f, width + 100, height);
        Assert.Equal(160, Width(f, 0), 0.5);
        Drag(f, 1, 300);
        Assert.InRange(Width(f, 0), 280, 320);
    }

    [AvaloniaFact]
    public async Task A_sidebar_dragged_wide_gives_way_to_the_header_and_comes_back()
    {
        await using var f = await FolderFixture.OpenAsync(3, width: 1440, height: 900);
        Settle(f);
        Drag(f, 1, 560);
        var chosen = Width(f, 0);
        Assert.InRange(chosen, 540, 580);

        await ResizeAsync(f, 900, 560);
        Assert.True(Width(f, 0) < chosen);
        NothingLeaves(f, "made narrow");

        await ResizeAsync(f, 1440, 900);
        Assert.Equal(chosen, Width(f, 0), 0.5);
    }

    [AvaloniaTheory]
    [InlineData(1100)]   // the right side gives way, then the sidebar
    [InlineData(960)]    // the right side lies over the grid
    public async Task Widths_the_person_dragged_come_back_when_there_is_room_again(int narrow)
    {
        await using var f = await FolderFixture.OpenAsync(3, width: 1440, height: 900);
        Settle(f);
        Drag(f, 1, 400);
        Drag(f, 3, 940);
        var (side, right) = (Width(f, 0), Width(f, 4));
        Assert.InRange(side, 390, 410);
        Assert.InRange(right, 480, 520);

        await ResizeAsync(f, narrow, 700);
        await ResizeAsync(f, 1440, 900);

        Assert.Equal(side, Width(f, 0), 0.5);
        Assert.Equal(right, Width(f, 4), 0.5);
    }
}
