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
    public async Task T_opens_the_tags_used_last_in_the_empty_box()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(2);
        await GiveAsync(p, await IdsAsync(p), new TagRequest(new TagRef("", "sky"), "sky"));
        await SelectAsync(p, 1);

        p.Press(Key.T, PhysicalKey.T);

        await p.PumpAsync(() => p.Library.Tags!.Box is { IsOpen: true }, "the recent tags");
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

        var name = Find<Button>(p, "PART_Name");
        var middle = name.TranslatePoint(new Point(name.Bounds.Width / 2, name.Bounds.Height / 2), p.Window)!.Value;
        p.Window.MouseDown(middle, MouseButton.Left);
        p.Window.MouseUp(middle, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("sky", p.Library.Search!.Text);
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
        Assert.Equal("width:>0 sky", p.Library.Search.Text);
        sky.Exclude.Execute(null);
        Assert.Equal("width:>0 sky -sky", p.Library.Search.Text);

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
        Assert.False(Find<Button>(p, "PART_Remove").IsVisible);
        Assert.False(Find<Border>(p, "RatingBar").IsEffectivelyEnabled);
        p.Press(Key.T, PhysicalKey.T);
        await p.SettleAsync();
        Assert.False(Box(p).IsFocused);
    }

    [AvaloniaFact]
    public async Task The_box_stays_while_the_tab_scrolls_and_many_tags_are_folded()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(1);
        var ids = await IdsAsync(p);
        await GiveAsync(p, ids, [.. Enumerable.Range(0, 3_000).Select(i => Tag($"tag{i:0000}"))]);
        await SelectAsync(p, 0);
        await p.PumpAsync(() => p.Library.Tags!.Entries.Count == 3_001, "the list");
        p.Window.UpdateLayout();

        var list = Find<ItemsControl>(p, "TagList");
        int Chips() => list.GetVisualDescendants().OfType<Curio.App.Controls.TagChip>().Count();
        Assert.Equal(60, Chips());
        var scroll = Find<ScrollViewer>(p, "InfoScroll");
        var box = Box(p);
        var before = box.TranslatePoint(default, p.Window);
        scroll.Offset = new Vector(0, 200);
        Dispatcher.UIThread.RunJobs();
        p.Window.UpdateLayout();

        Assert.Equal(200, scroll.Offset.Y);
        // The column scrolls as one: the box moves with the tags.
        Assert.Equal(before!.Value.Y - 200, box.TranslatePoint(default, p.Window)!.Value.Y);
        Assert.Equal(60, Chips());
        // The details of the file follow the tags.
        scroll.Offset = new Vector(0, 1_000_000);
        Dispatcher.UIThread.RunJobs();
        p.Window.UpdateLayout();
        Assert.True(p.Window.GetVisualDescendants().OfType<FactsPanel>().Single().IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task The_wheel_over_the_rating_buttons_does_not_rate()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(1);
        await SelectAsync(p, 0);
        await p.PumpAsync(() => p.Library.Tags!.Rating is not null, "the rating");
        var bar = Find<Border>(p, "RatingBar");
        bar.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First().Focus();
        Dispatcher.UIThread.RunJobs();
        p.Window.UpdateLayout();

        var middle = bar.TranslatePoint(new Point(bar.Bounds.Width / 2, bar.Bounds.Height / 2), p.Window)!.Value;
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

    // Tags every file with so many tags that the status bar shows the edit, and holds it after its first transaction.
    private static (Task Edit, Held Hold) HoldLargeEdit(GridRefreshTests.Page p, IReadOnlyList<long> ids)
    {
        var hold = new ManualResetEventSlim();   // not disposed: the worker may still be about to wait on it
        var written = false;
        p.Library.Edits!.Progressed = _ =>
        {
            Volatile.Write(ref written, true);
            hold.Wait(Ct);
        };
        var edit = p.Library.Edits.AddAsync(ids, [.. Enumerable.Range(0, 1_700).Select(i => Tag("t" + i))]);
        var start = Environment.TickCount64;
        while (!Volatile.Read(ref written))
        {
            Assert.True(Environment.TickCount64 - start < 30_000, "timed out waiting for the edit");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        return (edit, new Held(hold));
    }

    // Released also when the test fails, so that the library can close.
    private sealed class Held(ManualResetEventSlim hold) : IDisposable
    {
        public void Set() => hold.Set();

        public void Dispose() => hold.Set();
    }

    private static int Pairs(GridRefreshTests.Page p)
    {
        using var c = p.Library.Host!.Session.Db.OpenReader();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM file_tags";
        return Convert.ToInt32(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    [AvaloniaFact]
    public async Task A_del_that_finishes_during_a_held_edit_is_what_ctrl_z_undoes()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(3);
        var ids = await IdsAsync(p);
        await SelectAsync(p, 0);
        var (edit, hold) = HoldLargeEdit(p, ids);
        using var _ = hold;
        await p.Grid.Commands.TrashSelectedAsync();
        await p.PumpAsync(() => p.Grid.Items.Count == 2, "the Del");

        p.Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        await p.PumpAsync(() => p.Grid.Items.Count == 3, "the file back");
        hold.Set();
        await p.PumpAsync(() => edit.IsCompleted, "the edit");

        Assert.Equal(3 * 1_700, Pairs(p));      // the tagging stands
    }

    [AvaloniaFact]
    public async Task Ctrl_z_during_a_held_edit_says_that_it_will_be_undone()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(3);
        var ids = await IdsAsync(p);
        await SelectAsync(p, 0);
        var (edit, hold) = HoldLargeEdit(p, ids);
        using var _ = hold;
        await p.PumpAsync(() => p.Library.ActivityText.StartsWith("Tagging", StringComparison.Ordinal), "the progress");

        p.Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        Assert.EndsWith(" of 3 files. Undoing when this step ends", p.Library.ActivityText);
        p.Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        hold.Set();
        await p.PumpAsync(() => edit.IsCompleted && Pairs(p) == 0, "the undo");
        Assert.Equal("", p.Library.ActivityText);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_link_to_all_files_goes_when_an_edit_or_an_undo_changes_the_files(bool undo)
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(3);
        var ids = await IdsAsync(p);
        await p.Library.Edits!.AddAsync(ids, [Tag("sky")]);
        await p.Library.Host!.Tags.SetArchivedAsync([ids[1]], true, null, Ct);
        await p.RerunAsync();
        await p.PumpAsync(() => p.Grid.Items.Count == 2);
        await SelectAsync(p, 0);
        await p.PumpAsync(() => p.Library.Tags!.Entries.Count == 2, "the list");
        p.Library.Tags!.Groups[0].Tags[0].Search.Execute(null);
        await p.PumpAsync(() => p.Library.MoreText is not null, "the count");

        if (undo) p.Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        else await p.Library.Edits.RateAsync([ids[0]], FileRating.General);
        await p.PumpAsync(() => p.Library.MoreText is null, "the link to go");
    }
    [AvaloniaTheory]
    [InlineData(0)]   // the click
    [InlineData(1)]   // "Add to search"
    [InlineData(2)]   // "Exclude from search"
    public async Task A_tag_used_in_the_panel_on_the_tags_page_goes_back_to_the_last_file_view(int how)
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(3);
        var ids = await IdsAsync(p);
        await GiveAsync(p, ids, Tag("sky"));
        p.Library.SelectedView = p.Library.NavItems.Single(n => n.Key == "all");
        await p.PumpAsync(() => p.Grid.Items.Count == 3, "All files");
        await SelectAsync(p, 0);
        await p.PumpAsync(() => p.Library.Tags!.Entries.Count == 2, "the list");
        p.Library.SelectedView = p.Library.NavItems.Single(n => n.Key == "tags");
        Dispatcher.UIThread.RunJobs();
        var tag = p.Library.Tags!.Groups[0].Tags[0];

        (how switch { 0 => tag.Search, 1 => tag.AddToSearch, _ => tag.Exclude }).Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.False(p.Library.IsTagsView);
        Assert.Equal("all", p.Library.SelectedView!.Key);
        Assert.Equal(how == 2 ? "-sky" : "sky", p.Library.Search!.Text);
        await p.PumpAsync(() => p.Grid.Items.Count == (how == 2 ? 0 : 3), "the search");
    }

    [AvaloniaFact]
    public async Task Esc_in_the_tag_box_on_the_tags_page_goes_to_the_tag_list()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(2);
        var ids = await IdsAsync(p);
        await GiveAsync(p, ids, Tag("sky"));
        await SelectAsync(p, 0);
        p.Library.SelectedView = p.Library.NavItems.Single(n => n.Key == "tags");
        await p.PumpAsync(() => p.Library.TagsPage!.Rows.Count == 1 && p.Library.TagsPage.Idle.IsCompleted, "the tags");
        Box(p).Focus(NavigationMethod.Tab);
        Dispatcher.UIThread.RunJobs();

        p.Press(Key.Escape, PhysicalKey.Escape);
        if (Box(p).IsFocused) p.Press(Key.Escape, PhysicalKey.Escape);   // the first closed the suggestions

        var focused = Assert.IsAssignableFrom<Visual>(p.Window.FocusManager!.GetFocusedElement());
        var list = Find<ListBox>(p, "TagList");
        Assert.True(focused == list || list.IsVisualAncestorOf(focused), $"The focus is on {focused}.");
    }


    [AvaloniaFact]
    public async Task Undoing_a_large_edit_says_so_and_a_second_ctrl_z_undoes_nothing_older()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(3);
        var ids = await IdsAsync(p);
        await p.Library.Edits!.AddAsync(ids, [Tag("older")]);
        await p.Library.Edits.AddAsync(ids, [.. Enumerable.Range(0, 1_700).Select(i => Tag("t" + i))]);
        using var hold = new ManualResetEventSlim();
        var held = p.Library.Host!.Session.Db.Writer.RunAsync((_, _) => hold.Wait(TimeSpan.FromSeconds(30)) ? 1 : 0, Ct);
        try
        {
            p.Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
            Assert.Equal("Undoing…", p.Library.ActivityText);
            p.Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        }
        finally
        {
            hold.Set();
        }

        await held;
        await p.PumpAsync(() => p.Library.ActivityText == "", "the undo");
        Assert.Equal(3, Pairs(p));
        Assert.True(p.Library.Undo.CanUndo);
    }

    [AvaloniaFact]
    public async Task Cancel_shows_only_beside_the_edits_own_progress()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(3);
        var ids = await IdsAsync(p);
        var (edit, hold) = HoldLargeEdit(p, ids);
        using var _ = hold;
        await p.PumpAsync(() => p.Library.CanCancelEdit, "the progress");

        p.Library.ShowFilesActivity("Moving the files folder");
        Assert.False(p.Library.CanCancelEdit);
        Assert.False(Find<Button>(p, "CancelEditButton").IsVisible);
        p.Library.ShowFilesActivity(null);
        Assert.True(p.Library.CanCancelEdit);
        Assert.True(Find<Button>(p, "CancelEditButton").IsVisible);

        hold.Set();
        await p.PumpAsync(() => edit.IsCompleted, "the edit");
    }
}
