using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Tags;
using Curio.Data.Tags;
using Curio.Data.Tests;
using Xunit;
using static Curio.App.Tests.TagsPageFixture;

namespace Curio.App.Tests;

public class TagsPageSnapshotTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Window Show(TagsPageFixture f, string variant = "dark")
    {
        var window = new Window
        {
            Width = 1200, Height = 720, Content = new LibraryPage { DataContext = f.Page },
            RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static T Named<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static List<string> Texts(Control root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "")];

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task Tags_page(string variant)
    {
        await using var f = await OpenAsync();
        await SearchTestSupport.SeedAsync(f.Host, 12);
        await f.Host.Tags.AddGroupAsync("studio", "teal", false, Ct);
        await f.Host.Tags.ChangeGroupAsync(6, "Animation studio with a long name", "teal", Ct);
        long[] all = [.. Enumerable.Range(1, 12).Select(i => (long)i)];
        await f.Host.Tags.AddAsync(all, [new TagRequest(new TagRef("", "blue_sky"), "blue sky")], null, Ct);
        await f.Host.Tags.AddAsync(all[..3], [
            new TagRequest(new TagRef("artist", "wlop"), "WLOP"),
            new TagRequest(new TagRef("character", "saber"), "セイバー・オルタ（衛宮さんちの今日のごはん）とても長い名前のキャラクター"),
            new TagRequest(new TagRef("series", "a_very_long_name"), "a very long series name that goes on and on and cannot fit in its column"),
            new TagRequest(new TagRef("studio", "trigger"), "Trigger"),
            new TagRequest(new TagRef("meta", "wallpaper"), "wallpaper")], null, Ct);
        var sky = (await f.Host.Suggest.FindAsync("", "blue_sky", Ct))!.Id;
        await f.Host.Tags.AddSynonymAsync(await f.TagAsync("azure_sky", display: "azure sky"), sky, Ct);
        await f.Host.Tags.AddParentAsync(sky, await f.TagAsync("sky"), Ct);
        await f.ShowAsync();
        var window = Show(f, variant);
        try
        {
            await f.SettledAsync();
            var list = Named<ListBox>(window, "TagList");
            await UntilAsync(() => Texts(list).Contains("WLOP"), "the rows");
            f.Tags.Selection.Select(1);
            Dispatcher.UIThread.RunJobs();

            var texts = Texts(window);
            Assert.Contains(string.Format(Strings.TagsPageCount, 8), texts);
            Assert.Contains("Animation studio with a long name", texts);
            Assert.False(Named<ContentControl>(window, "SearchSlot").IsVisible);
            Assert.False(Named<ContentControl>(window, "GridSlot").IsEffectivelyVisible);
            var page = window.GetVisualDescendants().OfType<TagsPage>().Single();
            var right = page.Bounds.Width;
            Assert.All(list.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible),
                t => Assert.InRange(t.TranslatePoint(new Point(t.Bounds.Width, 0), page)!.Value.X, 0, right));
            Snapshots.Capture(window, $"tags-page-{variant}");

            f.Groups.Edit(f.Groups.Groups.Single(g => g.ColorKey == "teal"));
            Dispatcher.UIThread.RunJobs();
            Assert.True(Named<TextBox>(window, "GroupNameBox").IsEffectivelyVisible);
            Assert.True(Named<Button>(window, "GroupDelete").IsEffectivelyVisible);
            Snapshots.Capture(window, $"tags-page-group-{variant}");

            f.Groups.Edit(f.Groups.Groups.Single(g => g.Display == "artist"));
            Dispatcher.UIThread.RunJobs();
            Assert.False(Named<TextBox>(window, "GroupNameBox").IsEffectivelyVisible);
            Assert.False(Named<Button>(window, "GroupDelete").IsEffectivelyVisible);
            Snapshots.Capture(window, $"tags-page-builtin-{variant}");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task Tags_page_of_an_empty_library(string variant)
    {
        await using var f = await OpenAsync();
        await f.ShowAsync();
        var window = Show(f, variant);
        try
        {
            await f.SettledAsync();
            Assert.Contains(Strings.TagsPageNoTags, Texts(window));
            Snapshots.Capture(window, $"tags-page-empty-{variant}");
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task<(Window, ListBox)> ShowManyAsync(TagsPageFixture f, int count)
    {
        for (var i = 0; i < count; i++) await f.TagAsync($"t{i:D4}");
        await f.ShowAsync();
        var window = Show(f);
        await f.SettledAsync();
        var list = Named<ListBox>(window, "TagList");
        await UntilAsync(() => Texts(list).Contains("t0000"), "the rows");
        return (window, list);
    }

    private static string FirstShown(ListBox list) => list.GetVisualDescendants().OfType<ListBoxItem>()
        .Where(i => i.TranslatePoint(default, list) is { Y: > -1 })
        .OrderBy(i => i.TranslatePoint(default, list)!.Value.Y)
        .Select(i => ((TagRowViewModel)i.DataContext!).Name).First();

    [AvaloniaFact]
    public async Task The_list_keeps_its_place_and_selection_when_a_tag_appears_above()
    {
        await using var f = await OpenAsync();
        var (window, list) = await ShowManyAsync(f, 300);
        try
        {
            var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            list.ScrollIntoView(150);
            Dispatcher.UIThread.RunJobs();
            f.Tags.Selection.Select(148);
            list.ContainerFromIndex(148)!.Focus();
            Dispatcher.UIThread.RunJobs();
            await UntilAsync(() => list.GetVisualDescendants().OfType<ListBoxItem>().All(i => ((TagRowViewModel)i.DataContext!).IsLoaded), "the rows");
            var first = FirstShown(list);
            var offset = scroll.Offset.Y;
            Assert.True(offset > 1000);

            await f.TagAsync("a_new_one");
            await f.SettledAsync();

            Assert.Equal(301, f.Tags.Rows.Count);
            Assert.Equal(first, FirstShown(list));
            Assert.Equal([149], f.Tags.Selection.SelectedIndexes);
            Assert.True(list.ContainerFromIndex(149)!.IsFocused);
            Assert.InRange(scroll.Offset.Y - offset, 1, 60);   // one row further down

            f.Tags.Filter = "t00";
            await f.SettledAsync();
            Assert.Equal(0, scroll.Offset.Y);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Only_the_rows_on_screen_get_containers()
    {
        await using var f = await OpenAsync();
        var (window, list) = await ShowManyAsync(f, 400);
        try
        {
            Assert.InRange(list.GetVisualDescendants().OfType<ListBoxItem>().Count(), 5, 60);
            Assert.InRange(f.Tags.Rows.CachedCount, 5, 60);
            Assert.All(list.GetVisualDescendants().OfType<ListBoxItem>(),
                i => Assert.Equal(((TagRowViewModel)i.DataContext!).AccessibleName, Avalonia.Automation.AutomationProperties.GetName(i)));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Enter_and_a_double_click_search_for_the_tag()
    {
        await using var f = await OpenAsync();
        var (window, list) = await ShowManyAsync(f, 3);
        try
        {
            var filter = Named<TextBox>(window, "TagFilter");
            filter.Focus();
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.True(list.ContainerFromIndex(0)!.IsFocused);
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await f.SettledAsync();
            Assert.Equal("tag:\"t0001\"", f.Page.Search!.Text);

            await f.ShowAsync();
            Dispatcher.UIThread.RunJobs();
            var row = (Control)list.ContainerFromIndex(2)!;
            var at = row.TranslatePoint(new Point(20, row.Bounds.Height / 2), window)!.Value;
            for (var i = 0; i < 2; i++)
            {
                window.MouseDown(at, MouseButton.Left);
                window.MouseUp(at, MouseButton.Left);
            }

            await f.SettledAsync();
            Assert.Equal("tag:\"t0002\"", f.Page.Search.Text);
            Assert.False(f.Page.IsTagsView);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_group_editor_works_from_the_keyboard_and_the_colour_picker()
    {
        await using var f = await OpenAsync();
        await f.ShowAsync();
        var window = Show(f);
        try
        {
            f.Groups.BeginAdd();
            Dispatcher.UIThread.RunJobs();
            var name = Named<TextBox>(window, "GroupNameBox");
            Assert.True(name.IsFocused);
            window.KeyTextInput("studio");
            var colours = Named<ListBox>(window, "GroupColors");
            var red = (Control)colours.ContainerFromIndex(1)!;
            var at = red.TranslatePoint(new Point(red.Bounds.Width / 2, red.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Assert.Equal("red", f.Groups.EditColor);
            name.Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await f.SettledAsync();
            Assert.Equal("studio", f.Host.Tags.Groups[^1].Display);
            Assert.Equal("red", f.Host.Tags.Groups[^1].Color);
            Assert.False(f.Groups.IsEditing);

            f.Groups.Edit(f.Groups.Groups[^1]);
            Dispatcher.UIThread.RunJobs();
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.False(f.Groups.IsEditing);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Going_back_to_the_files_keeps_the_grid_where_it_was()
    {
        await using var f = await OpenAsync();
        await SearchTestSupport.SeedAsync(f.Host, 200);
        var window = Show(f);
        try
        {
            f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "all");
            await UntilAsync(() => f.Page.Grid!.Items.Count == 200, "the files");
            var grid = window.GetVisualDescendants().OfType<ResultsGrid>().Single();
            var tiles = grid.GetVisualDescendants().OfType<ListBox>().Single();
            var scroll = tiles.GetVisualDescendants().OfType<ScrollViewer>().First();
            scroll.Offset = new Vector(0, 2000);
            Dispatcher.UIThread.RunJobs();
            var offset = scroll.Offset.Y;
            Assert.True(offset > 1000);
            Assert.True(f.Page.Grid!.Player.InViewCount > 0);

            await f.ShowAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.False(grid.IsEffectivelyVisible);
            Assert.Equal(0, f.Page.Grid.Player.InViewCount);   // nothing plays behind the Tags page
            f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "all");
            Dispatcher.UIThread.RunJobs();

            Assert.True(grid.IsEffectivelyVisible);
            Assert.Equal(offset, scroll.Offset.Y);
            Assert.True(f.Page.Grid.Player.InViewCount > 0);
        }
        finally
        {
            window.Close();
        }
    }
}
