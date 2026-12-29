using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Themes;
using Curio.App.ViewModels;
using Xunit;

namespace Curio.App.Tests;

/// <summary>The keyboard on the library page: the order of Tab, a focus that is seen, and one that is never lost.</summary>
public class KeyboardOrderTests
{
    private static async Task<FolderFixture> OpenAsync(int width = 1440, int height = 900)
    {
        var f = await FolderFixture.OpenAsync(6, width: width, height: height);
        var prints = await f.FolderAsync("Японские гравюры");
        await f.FolderAsync("Хиросигэ", prints);
        await f.FolderAsync("Картины");
        await f.Host.Folders.SaveSmartAsync("Ночь",
            new Curio.Data.Folders.SmartSearch("night", Curio.Core.Search.LibraryView.All, Curio.Core.Search.SortOrder.Default),
            TestContext.Current.CancellationToken);
        await f.Host.Tags.AddAsync([f.Files[0], f.Files[1]], [TagFixture.Tag("tiger"), TagFixture.Tag("jungle")], null,
            TestContext.Current.CancellationToken);
        await f.UntilAsync(() => f.Page.SmartFolders!.Rows.Count == 1, "the smart folder");
        f.Page.Grid!.Selection.Source = f.Page.Grid.Items;
        f.Page.Grid.Selection.Select(5);
        f.Page.ShowSelection();
        await f.UntilAsync(() => f.Page.Tags!.Idle.IsCompleted && f.Page.Tags.Entries.Count > 0, "the tags");
        TagChipsTests.Pump(f);
        return f;
    }

    private static Control? Focused(Window window) => window.FocusManager?.GetFocusedElement() as Control;

    private static string Region(Control control)
    {
        foreach (var at in control.GetSelfAndVisualAncestors().OfType<Control>())
        {
            switch (at.Name)
            {
                case "HeaderSlot": return "header";
                case "Sidebar": return "sidebar";
                case "TitleRow": return "title row";
                case "FilesArea" or "TagsPageSlot": return "grid";
                case "Inspector": return "right side";
            }
        }

        return control is GridSplitter ? "splitter" : $"elsewhere ({control.GetType().Name} {control.Name})";
    }

    [AvaloniaTheory, MemberData(nameof(PackData.Keys), MemberType = typeof(PackData))]
    public async Task Tab_goes_round_in_the_order_of_the_page(string key)
    {
        App.Themes.Apply(key, ThemeMode.System);
        using var restore = new Restore();
        await using var f = await OpenAsync();
        var window = f.Window;
        window.FocusManager!.Focus(null);

        var seen = new List<Control>();
        var regions = new List<string>();
        for (var i = 0; i < 300; i++)
        {
            f.Press(Key.Tab, PhysicalKey.Tab);
            var now = Focused(window);
            Assert.NotNull(now);
            if (seen.Count > 0 && ReferenceEquals(now, seen[0])) break;
            Assert.DoesNotContain(now, seen);   // no trap short of going round
            seen.Add(now);
            var region = Region(now);
            if (region != "splitter" && (regions.Count == 0 || regions[^1] != region)) regions.Add(region);
        }

        Assert.Equal(["header", "sidebar", "title row", "grid", "right side"], regions);

        // And back the other way.
        f.Press(Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        Assert.Same(seen[^1], Focused(window));
    }

    private sealed class Restore : IDisposable
    {
        public void Dispose() => App.Themes.Apply("curio", ThemeMode.System);
    }

    // Arrows move through the sidebar's rows, and the row that has the keys is outlined.
    [AvaloniaTheory]
    [InlineData("FolderList")]
    [InlineData("SmartList")]
    public async Task A_sidebar_row_reached_by_the_arrows_shows_the_outline(string name)
    {
        await using var f = await OpenAsync();
        await f.Host.Folders.SaveSmartAsync("Море",
            new Curio.Data.Folders.SmartSearch("sea", Curio.Core.Search.LibraryView.All, Curio.Core.Search.SortOrder.Default),
            TestContext.Current.CancellationToken);
        await f.UntilAsync(() => f.Page.SmartFolders!.Rows.Count == 2, "both");
        TagChipsTests.Pump(f);
        var list = f.Named<ListBox>(name);
        var first = (ListBoxItem)list.ContainerFromIndex(0)!;
        for (var i = 0; i < 60 && !ReferenceEquals(Focused(f.Window), first); i++) f.Press(Key.Tab, PhysicalKey.Tab);
        Assert.Same(first, Focused(f.Window));
        Outlined(f.Window, first);

        f.Press(Key.Down, PhysicalKey.ArrowDown);

        var next = (ListBoxItem)list.ContainerFromIndex(1)!;
        Assert.Same(next, Focused(f.Window));
        Outlined(f.Window, next);
    }

    private static void Outlined(Window window, Control control)
    {
        TagChipsTests.Pump2(window);
        var layer = AdornerLayer.GetAdornerLayer(control)!;
        var outline = Assert.Single(layer.Children.OfType<Border>(), b => b.Name == "FocusOutline");
        Assert.Same(control, AdornerLayer.GetAdornedElement(outline));
        Assert.True(outline.IsEffectivelyVisible && outline.Bounds is { Width: > 0, Height: > 0 }, $"{outline.Bounds}");
        Assert.NotNull(outline.BorderBrush);
    }

    // What closes hands the focus on: it is never left on nothing or on something out of sight.
    [AvaloniaTheory]
    [InlineData(1440, RightPaneTab.Jobs)]
    [InlineData(1440, RightPaneTab.Review)]
    [InlineData(1440, RightPaneTab.Check)]
    [InlineData(900, RightPaneTab.Jobs)]
    [InlineData(900, RightPaneTab.Info)]
    public async Task Focus_is_not_lost_when_the_right_side_closes(int width, RightPaneTab tab)
    {
        await using var f = await OpenAsync(width, 560);
        f.Page.RightPane.Open(tab);
        TagChipsTests.Pump(f);
        var inside = f.Named<Border>("Inspector").GetVisualDescendants().OfType<Control>()
            .First(c => c.Focusable && c.IsEffectivelyEnabled && c.IsEffectivelyVisible);
        inside.Focus(NavigationMethod.Tab);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(inside, Focused(f.Window));

        f.Press(Key.Escape, PhysicalKey.Escape);
        for (var i = 0; i < 3; i++) TagChipsTests.Pump(f);

        var now = Focused(f.Window);
        Assert.NotNull(now);
        Assert.True(now.IsEffectivelyVisible, $"the focus is on a hidden {now.GetType().Name} {now.Name}");
    }
}
