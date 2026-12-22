using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Data.Tags;
using static Curio.App.Tests.TagFixture;

namespace Curio.App.Tests;

/// <summary>The tag box and panel in the shell's window, over a real library.</summary>
public class TagPanelPageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static T Find<T>(GridRefreshTests.Page p, string name) where T : Control =>
        p.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static TextBox Box(GridRefreshTests.Page p) => Find<TextBox>(p, "TagText");

    private static async Task<IReadOnlyList<long>> IdsAsync(GridRefreshTests.Page p)
    {
        await p.PumpAsync(() => p.Grid.Items.Count > 0);
        return [.. Enumerable.Range(0, p.Grid.Items.Count).Select(p.Grid.Items.IdAt)];
    }

    private static Task GiveAsync(GridRefreshTests.Page p, IReadOnlyList<long> files, params TagRequest[] tags) =>
        p.Library.Host!.Tags.AddAsync(files, tags, null, Ct);

    private static string[] Given(GridRefreshTests.Page p, long file)
    {
        using var c = p.Library.Host!.Session.Db.OpenReader();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT t.name FROM file_tags ft JOIN tags t ON t.id = ft.tag_id WHERE ft.file_id = " + file + " ORDER BY 1";
        using var r = cmd.ExecuteReader();
        var names = new List<string>();
        while (r.Read()) names.Add(r.GetString(0));
        return [.. names];
    }

    private static async Task SelectAsync(GridRefreshTests.Page p, int index)
    {
        p.ClickTile(index);
        await p.PumpAsync(() => p.Library.Tags!.HasFiles && p.Library.Tags.Idle.IsCompleted, "the panel");
    }

    private static async Task TypeAndEnterAsync(GridRefreshTests.Page p, string text)
    {
        p.Window.KeyTextInput(text);
        Dispatcher.UIThread.RunJobs();
        p.Press(Key.Enter, PhysicalKey.Enter);
        await p.PumpAsync(() => Box(p).Text is null or "" && !p.Library.Edits!.IsWorking, "the tag");
    }

    [AvaloniaFact]
    public async Task T_focuses_the_box_enter_adds_and_stays_and_esc_goes_back_to_the_tile()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(3);
        await SelectAsync(p, 1);
        var file = p.Grid.Items.IdAt(1);

        p.Press(Key.T, PhysicalKey.T);
        await p.PumpAsync(() => Box(p).IsFocused, "the box");
        await TypeAndEnterAsync(p, "sky");

        Assert.Equal(["sky"], Given(p, file));
        Assert.True(Box(p).IsFocused);
        await p.PumpAsync(() => p.Library.Tags!.Entries.Count == 2, "the list");

        p.Press(Key.Escape, PhysicalKey.Escape);   // closes a list, if one opened
        if (Box(p).IsFocused) p.Press(Key.Escape, PhysicalKey.Escape);
        Assert.False(Box(p).IsFocused);
        Assert.Equal(1, p.FocusedIndex);
    }

    [AvaloniaFact]
    public async Task T_typed_in_a_text_box_is_text()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(2);
        await SelectAsync(p, 0);
        p.Search.Focus();
        Dispatcher.UIThread.RunJobs();

        p.Press(Key.T, PhysicalKey.T);
        await p.SettleAsync();

        Assert.True(p.Search.IsFocused);
        Assert.False(Box(p).IsFocused);
    }

    [AvaloniaFact]
    public async Task Alt_arrows_move_to_the_neighbour_file_and_keep_the_box()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(3);
        await SelectAsync(p, 1);
        var ids = await IdsAsync(p);
        p.Press(Key.T, PhysicalKey.T);
        await p.PumpAsync(() => Box(p).IsFocused, "the box");

        p.Press(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Alt);
        Assert.Equal([ids[2]], p.Grid.SelectedIds());
        Assert.True(Box(p).IsFocused);
        p.Press(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Alt);   // the last file stays
        Assert.Equal([ids[2]], p.Grid.SelectedIds());
        await TypeAndEnterAsync(p, "last");

        p.Press(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        p.Press(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        Assert.Equal([ids[0]], p.Grid.SelectedIds());
        await TypeAndEnterAsync(p, "first");

        Assert.Equal(["last"], Given(p, ids[2]));
        Assert.Equal(["first"], Given(p, ids[0]));
        Assert.Empty(Given(p, ids[1]));
        Assert.True(Box(p).IsFocused);
    }

    [AvaloniaFact]
    public async Task A_click_searches_in_the_view_and_offers_the_matches_in_all_files()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(5);
        var ids = await IdsAsync(p);
        await GiveAsync(p, ids, Tag("sky"));
        await p.Library.Host!.Tags.SetArchivedAsync([ids[1], ids[2], ids[3]], true, null, Ct);
        await p.RerunAsync();
        await p.PumpAsync(() => p.Grid.Items.Count == 2);
        await SelectAsync(p, 0);
        await p.PumpAsync(() => p.Library.Tags!.Entries.Count == 2, "the list");

        var name = Find<Button>(p, "NameButton");
        var middle = name.TranslatePoint(new Point(name.Bounds.Width / 2, name.Bounds.Height / 2), p.Window)!.Value;
        p.Window.MouseDown(middle, MouseButton.Left);
        p.Window.MouseUp(middle, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("tag:\"sky\"", p.Library.Search!.Text);
        await p.PumpAsync(() => p.Library.MoreText is not null, "the count");
        Assert.Equal("3 more in All files", p.Library.MoreText);
        var link = Find<Button>(p, "MoreInAllLink");
        Assert.True(link.IsVisible);
        p.Window.UpdateLayout();
        Snapshots.Capture(p.Window, "tags-more-in-all");
        Assert.Equal(2, p.Grid.Items.Count);

        link.Command!.Execute(null);
        await p.PumpAsync(() => p.Grid.Items.Count == 5);
        Assert.Equal("all", p.Library.SelectedView!.Key);
        Assert.Null(p.Library.MoreText);
    }

    [AvaloniaFact]
    public async Task Add_to_search_and_exclude_extend_it_and_a_new_search_drops_the_link()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(2);
        var ids = await IdsAsync(p);
        await GiveAsync(p, [ids[0]], Tag("sky"));
        await SelectAsync(p, 0);
        await p.PumpAsync(() => p.Library.Tags!.Entries.Count == 2, "the list");
        var sky = p.Library.Tags!.Groups[0].Tags[0];
        p.Library.Search!.Text = "width:>0";

        sky.AddToSearch.Execute(null);
        Assert.Equal("width:>0 tag:\"sky\"", p.Library.Search.Text);
        sky.Exclude.Execute(null);
        Assert.Equal("width:>0 tag:\"sky\" -tag:\"sky\"", p.Library.Search.Text);

        p.Library.Search.Text = "";
        p.Library.Search.SubmitNow();
        await p.SettleAsync();
        Assert.Null(p.Library.MoreText);
    }

    [AvaloniaFact]
    public async Task In_the_trash_there_is_no_box_and_nothing_to_remove()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(2);
        var ids = await IdsAsync(p);
        await GiveAsync(p, ids, Tag("sky"));
        await SelectAsync(p, 0);
        await p.Grid.Commands.TrashSelectedAsync();
        p.Library.SelectedView = p.Library.NavItems.First(n => n.Key == "trash");
        await p.PumpAsync(() => p.Grid.IsTrashView && p.Grid.Items.Count == 1);
        await SelectAsync(p, 0);
        await p.PumpAsync(() => p.Library.Tags!.Entries.Count == 2, "the list");

        Assert.False(Find<Border>(p, "TagBoxSlot").IsVisible);
        Assert.True(Find<TextBlock>(p, "TrashNote").IsVisible);
        Assert.False(Find<Button>(p, "RemoveButton").IsVisible);
        Assert.False(Find<ComboBox>(p, "RatingPicker").IsEnabled);
        p.Press(Key.T, PhysicalKey.T);
        await p.SettleAsync();
        Assert.False(Box(p).IsFocused);
    }

    [AvaloniaFact]
    public async Task The_box_stays_while_the_tab_scrolls_and_many_tags_are_virtualized()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(1);
        var ids = await IdsAsync(p);
        await GiveAsync(p, ids, [.. Enumerable.Range(0, 3_000).Select(i => Tag($"tag{i:0000}"))]);
        await SelectAsync(p, 0);
        await p.PumpAsync(() => p.Library.Tags!.Entries.Count == 3_001, "the list");
        p.Window.UpdateLayout();

        var list = Find<ItemsControl>(p, "TagList");
        Assert.InRange(list.GetRealizedContainers().Count(), 1, 200);
        var scroll = Find<ScrollViewer>(p, "InfoScroll");
        var box = Box(p);
        var before = box.TranslatePoint(default, p.Window);
        scroll.Offset = new Vector(0, 5_000);
        Dispatcher.UIThread.RunJobs();
        p.Window.UpdateLayout();

        Assert.Equal(5_000, scroll.Offset.Y);
        Assert.Equal(before, box.TranslatePoint(default, p.Window));
        Assert.InRange(list.GetRealizedContainers().Count(), 1, 200);
        // The details of the file follow the tags.
        scroll.Offset = new Vector(0, 1_000_000);
        Dispatcher.UIThread.RunJobs();
        p.Window.UpdateLayout();
        Assert.True(p.Window.GetVisualDescendants().OfType<InspectorPanel>().Single().IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task The_wheel_over_the_closed_rating_picker_does_not_rate()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(1);
        await SelectAsync(p, 0);
        await p.PumpAsync(() => p.Library.Tags!.Rating is not null, "the rating");
        var picker = Find<ComboBox>(p, "RatingPicker");
        picker.Focus();
        Dispatcher.UIThread.RunJobs();
        p.Window.UpdateLayout();

        var middle = picker.TranslatePoint(new Point(picker.Bounds.Width / 2, picker.Bounds.Height / 2), p.Window)!.Value;
        p.Window.MouseWheel(middle, new Vector(0, -1));
        await p.SettleAsync();

        Assert.Equal("Not rated", p.Library.Tags!.Rating?.Text);
        Assert.False(p.Library.Edits!.IsWorking);
        Assert.False(p.Library.Undo.CanUndo);
    }

    [AvaloniaFact]
    public async Task Ctrl_z_undoes_the_tag_just_added()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(1);
        var ids = await IdsAsync(p);
        await SelectAsync(p, 0);
        p.Press(Key.T, PhysicalKey.T);
        await p.PumpAsync(() => Box(p).IsFocused, "the box");
        await TypeAndEnterAsync(p, "sky");
        p.Press(Key.Escape, PhysicalKey.Escape);
        if (Box(p).IsFocused) p.Press(Key.Escape, PhysicalKey.Escape);

        p.Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        await p.PumpAsync(() => Given(p, ids[0]).Length == 0, "the undo");
        await p.PumpAsync(() => p.Library.Tags!.HasNoTags, "the panel");
    }

    [AvaloniaFact]
    public async Task Closing_during_an_edit_and_a_count_neither_hangs_nor_touches_the_page()
    {
        var p = await GridRefreshTests.Page.OpenAsync(2);
        var ids = await IdsAsync(p);
        await SelectAsync(p, 0);
        var panel = p.Library.Tags!;
        var edits = p.Library.Edits!;
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        panel.Counting = ct => held.Task.WaitAsync(ct);
        var edit = edits.AddAsync(ids, [Tag("sky")]);
        panel.Show([ids[1]], false);
        var toasts = p.Toasts.Shown.Count;

        await p.DisposeAsync();   // closes the library through the shell

        Assert.True(edit.IsCompleted);
        Assert.True(panel.Idle.IsCompleted);
        Assert.Equal(toasts, p.Toasts.Shown.Count);
        held.SetResult();
    }
}
