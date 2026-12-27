using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Tags;
using static Curio.App.Tests.TagChipsTests;
using static Curio.App.Tests.TagFixture;

namespace Curio.App.Tests;

/// <summary>Filling the tag list step by step, editing it in place, and where the focus and a chip's menu go.</summary>
public class TagPanelFixTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TagPanel Panel(FolderFixture f) => f.Window.GetVisualDescendants().OfType<TagPanel>().Single();

    private static List<TagChip> Chips(FolderFixture f) =>
        [.. Panel(f).GetVisualDescendants().OfType<TagChip>().Where(c => c.IsEffectivelyVisible)];

    private static TagChip Chip(FolderFixture f, string name) => Chips(f).Single(c => c.Text == name);

    private static Button Part(TagChip chip, string name) => chip.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);

    private static TagRequest[] Numbered(int count) => [.. Enumerable.Range(0, count).Select(i => Tag($"tag{i:0000}"))];

    private static async Task<FolderFixture> ShowingAsync(int files, params string[] tags)
    {
        var f = await TagChipsTests.OpenAsync(files);
        await f.Host.Tags.AddAsync([f.Files[0]], [.. tags.Select(t => Tag(t))], null, Ct);
        await SelectAsync(f, 0);
        await f.UntilAsync(() => Chips(f).Count == tags.Length, "the chips");
        return f;
    }

    private static object? Focused(FolderFixture f) => f.Window.FocusManager!.GetFocusedElement();

    [AvaloniaFact]
    public async Task The_menu_key_opens_the_menu_under_its_chip_wherever_the_pointer_is()
    {
        await using var f = await ShowingAsync(2, "apple", "pear");
        var name = Part(Chip(f, "pear"), "PART_Name");
        name.Focus(NavigationMethod.Tab);
        f.Window.MouseMove(new Point(20, 800));
        Pump(f);

        f.Press(Key.Apps, PhysicalKey.ContextMenu);
        Pump(f);

        var chip = Chip(f, "pear");
        var menu = chip.ContextMenu!;
        Assert.True(menu.IsOpen);
        var at = menu.PointToScreen(default);
        var under = chip.PointToScreen(new Point(0, chip.Bounds.Height));
        Assert.InRange(at.Y - under.Y, -2, 8);
        Assert.InRange(at.X - under.X, -200, 8);   // at the chip's left edge, or moved left to stay in the window
        menu.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Taking_a_tag_off_by_keyboard_focuses_the_next_chip_then_the_one_before_then_the_box(bool cross)
    {
        await using var f = await ShowingAsync(2, "apple", "banana", "cherry");

        async Task RemoveAsync(string tag)
        {
            var from = Part(Chip(f, tag), cross ? "PART_Remove" : "PART_Name");
            from.Focus(NavigationMethod.Tab);
            f.Press(cross ? Key.Enter : Key.Delete, cross ? PhysicalKey.Enter : PhysicalKey.Delete);
            await f.UntilAsync(() => Chips(f).All(c => c.Text != tag), "taken off");
            Pump(f);
        }

        await RemoveAsync("banana");
        Assert.Same(Part(Chip(f, "cherry"), "PART_Name"), Focused(f));
        await RemoveAsync("cherry");
        Assert.Same(Part(Chip(f, "apple"), "PART_Name"), Focused(f));
        await RemoveAsync("apple");
        await f.UntilAsync(() => Focused(f) is TextBox { Name: "TagText" }, "the tag box");
    }

    [AvaloniaFact]
    public async Task An_edit_touches_only_the_chips_that_came_went_or_changed()
    {
        await using var f = await ShowingAsync(2, "apple", "banana", "cherry");
        var (apple, cherry) = (Chip(f, "apple"), Chip(f, "cherry"));

        await f.Page.Edits!.AddAsync([f.Files[0]], [Tag("blueberry")]);
        await f.UntilAsync(() => Chips(f).Count == 4, "added");

        Assert.Equal(["apple", "banana", "blueberry", "cherry"], Chips(f).Select(c => c.Text));
        Assert.Same(apple, Chip(f, "apple"));
        Assert.Same(cherry, Chip(f, "cherry"));

        await f.Page.Edits!.RemoveAsync([f.Files[0]], [f.Page.Tags!.Groups[0].Tags.Single(t => t.Row.Name == "banana").Row.Tag]);
        await f.UntilAsync(() => Chips(f).Count == 3, "removed");
        Assert.Same(apple, Chip(f, "apple"));
        Assert.Same(cherry, Chip(f, "cherry"));
    }

    [AvaloniaTheory]
    [InlineData(60)]
    [InlineData(341)]
    public async Task A_tag_added_to_a_group_shown_whole_is_shown_too(int tags)
    {
        await using var f = await TagChipsTests.OpenAsync(2);
        await f.Host.Tags.AddAsync([f.Files[0]], Numbered(tags), null, Ct);
        await SelectAsync(f, 0);
        await f.UntilAsync(() => Chips(f).Count == 60, "the chips");
        if (tags > 60)
        {
            f.Page.Tags!.Groups[0].ShowMore.Execute(null);
            await f.UntilAsync(() => Chips(f).Count == tags, "all");
        }

        await f.Page.Edits!.AddAsync([f.Files[0]], [Tag("zz")]);

        await f.UntilAsync(() => Chips(f).Count == tags + 1, "the new one too");
        Assert.False(f.Page.Tags!.Groups[0].HasMore);
    }

    [AvaloniaFact]
    public async Task Chips_come_in_steps_with_the_buttons_right_and_another_selection_stops_them()
    {
        await using var f = await TagFixture.OpenAsync(2);
        await f.GiveAsync([f.Files[0]], Numbered(100));
        await f.GiveAsync([f.Files[1]], Tag("sky"));
        var queue = new QueuedUiDispatcher();
        var panel = new TagPanelViewModel(f.Host, f.Ui with { Dispatcher = queue }, f.Edits);
        var now = 0L;
        panel.Clock = () => now += System.Diagnostics.Stopwatch.Frequency / 500;   // every look finds 2 ms gone
        async Task ReadAsync(long file)
        {
            panel.Show([file], false);
            await panel.Idle;
        }

        await ReadAsync(f.Files[0]);
        queue.RunOne();   // the answer
        var group = Assert.Single(panel.ShownGroups);
        var first = group.Shown.Count;
        Assert.InRange(first, 20, 59);
        Assert.True(group.HasMore);
        Assert.Equal("Show all 100", group.MoreText);

        queue.RunOne();
        Assert.InRange(group.Shown.Count, first + 1, first + 20);

        await ReadAsync(f.Files[1]);
        var stopped = group.Shown.Count;
        while (queue.Count > 0)
        {
            queue.RunOne();
            Assert.InRange(group.Shown.Count, 0, stopped);   // taken down, never filled further
        }

        Assert.Equal(["sky"], panel.ShownGroups.Single().Shown.Select(t => t.Row.Name));
        Assert.Single(panel.Lists);

        await panel.CloseAsync();
    }

    [AvaloniaFact]
    public async Task The_tag_box_stays_where_it_is_while_stepping_through_files()
    {
        await using var f = await TagChipsTests.OpenAsync(10);
        var ids = f.Files;
        await RightSideTests.PutPicturesAsync(f, ids);
        await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO file_names(file_id, name, source, first_seen) SELECT id, 'file_' || id || '.png', 'import', 1 FROM files";
            return cmd.ExecuteNonQuery();
        }, Ct);
        await f.Host.Tags.AddAsync(ids, [Tag("sky"), Tag("jungle")], null, Ct);
        f.Page.Grid!.Selection.Select(0);
        await f.UntilAsync(() => f.Page.Preview!.Picture is not null && f.Page.Tags!.Idle.IsCompleted, "the first");
        Pump(f);
        var box = f.Named<Border>("TagBoxSlot");
        double Y() => box.TranslatePoint(default, f.Window)!.Value.Y;
        var y = Y();
        var seen = new List<double>();
        f.Window.LayoutUpdated += (_, _) =>
        {
            if (box.IsEffectivelyVisible) seen.Add(Y());
        };

        for (var i = 1; i < 10; i++)
        {
            var name = f.Page.Preview!.FileName;
            f.Page.Grid.Selection.Clear();
            f.Page.Grid.Selection.Select(i);
            f.Page.ShowSelection();
            Pump(f);
            Assert.True(f.Page.Inspector!.HasFile);
            await f.UntilAsync(() => f.Page.Preview.FileName != name && f.Page.Preview.Picture is not null && f.Page.Tags!.Idle.IsCompleted,
                "the next");
            Pump(f);
        }

        Assert.All(seen, at => Assert.Equal(y, at, 0.5));
        Assert.NotEmpty(seen);
    }

    [AvaloniaTheory]
    [InlineData(4, false)]
    [InlineData(60, true)]
    public async Task Groups_are_virtualized_only_when_there_are_very_many(int groups, bool virtualized)
    {
        await using var f = await TagChipsTests.OpenAsync(2);
        for (var i = 0; i < groups; i++) await f.Host.Tags.AddGroupAsync($"g{i:000}", "blue", false, Ct);
        await f.Host.Tags.AddAsync([f.Files[0]], [.. Enumerable.Range(0, groups).Select(i => Tag($"t{i:000}", $"g{i:000}"))], null, Ct);
        await SelectAsync(f, 0);
        await f.UntilAsync(() => f.Page.Tags!.ShownGroups.Count == groups, "the groups");
        Pump(f);

        var list = Panel(f).GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Name == "TagGroups" && c.IsVisible);
        Assert.Equal(virtualized, list.ItemsPanelRoot is VirtualizingStackPanel);
        Assert.NotEmpty(Chips(f));
    }
}
