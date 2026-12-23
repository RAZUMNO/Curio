using System.Globalization;
using Avalonia.Headless.XUnit;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Data.Tags;
using Curio.Data.Tests;
using Xunit;
using static Curio.App.Tests.TagsPageFixture;

namespace Curio.App.Tests;

public class TagsPageViewModelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Format(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    [AvaloniaFact]
    public async Task Every_tag_is_listed_with_its_group_files_synonyms_and_parents()
    {
        await using var f = await OpenAsync();
        await SearchTestSupport.SeedAsync(f.Host, 2);
        await f.Host.Tags.AddAsync([1, 2], [new TagRequest(new TagRef("character", "saber"), "Saber\u202E")], null, Ct);
        var saber = (await f.Host.Suggest.FindAsync("character", "saber", Ct))!.Id;
        var sabre = await f.TagAsync("sabre");
        var fate = await f.TagAsync("fate", "series");
        await f.Host.Tags.AddSynonymAsync(sabre, saber, Ct);
        await f.Host.Tags.AddParentAsync(saber, fate, Ct);

        await f.ShowAsync();
        var rows = await f.RowsAsync();

        Assert.Equal(["fate", "Saber", "sabre"], rows.Select(r => r.Name));
        var row = rows[1];
        Assert.Equal(("character", "green", "2", "1", "1"), (row.GroupText, row.ColorKey, row.FilesText, row.SynonymsText, row.ParentsText));
        Assert.Null(row.SynonymOfText);
        Assert.Equal(("general", "blue", "0"), (rows[2].GroupText, rows[2].ColorKey, rows[2].FilesText));
        Assert.Equal(Format(Strings.TagsPageSynonymOf, "character:Saber"), rows[2].SynonymOfText);
        Assert.Equal(Format(Strings.TagsPageRowName, "Saber", "character", Format(Strings.TagsFileCount, 2)), row.AccessibleName);
        Assert.Equal(Format(Strings.TagsPageCount, 3), f.Tags.CountText);
        Assert.False(f.Tags.IsEmpty);
    }

    [AvaloniaFact]
    public async Task Counts_that_are_worked_out_later_are_shown_without_a_reload()
    {
        await using var f = await OpenAsync();
        await SearchTestSupport.SeedAsync(f.Host, 9);
        await f.Host.Tags.AddAsync([1], [new TagRequest(new TagRef("", "child"), "child")], null, Ct);
        await f.Host.Tags.AddAsync([2, 3, 4, 5, 6, 7, 8, 9], [new TagRequest(new TagRef("", "other"), "other")], null, Ct);
        var child = (await f.Host.Suggest.FindAsync("", "child", Ct))!.Id;
        var other = (await f.Host.Suggest.FindAsync("", "other", Ct))!.Id;
        var parent = await f.TagAsync("parent");
        var top = await f.TagAsync("top");
        await f.Host.Tags.AddParentAsync(child, parent, Ct);
        await f.Host.Matches.StartAsync(_ => Task.CompletedTask, Ct);
        await f.ShowAsync();
        Assert.Equal(["child 1", "other 8", "parent 1", "top 0"], await CountsAsync());

        await f.Host.Tags.MergeAsync(other, child, keepSynonym: false, Ct);
        await f.Host.Tags.AddParentAsync(parent, top, Ct);

        string[] expected = ["child 9", "parent 9", "top 9"];
        await UntilAsync(() => f.Tags.Rows.Count == 3
            && Enumerable.Range(0, 3).Select(i => $"{f.Tags.Rows[i].Name} {f.Tags.Rows[i].FilesText}").SequenceEqual(expected), "the new counts");

        // After closing the counter is not listened to any more.
        await f.Tags.CloseAsync();
        f.Host.Matches.NoteAll();
        await f.Host.Matches.WhenIdle;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(f.Tags.Idle.IsCompleted);

        async Task<string[]> CountsAsync() => [.. (await f.RowsAsync()).Select(r => $"{r.Name} {r.FilesText}")];
    }

    [AvaloniaFact]
    public async Task The_filter_and_the_sort_read_the_list_again()
    {
        await using var f = await OpenAsync();
        await SearchTestSupport.SeedAsync(f.Host, 3);
        await f.Host.Tags.AddAsync([1], [new TagRequest(new TagRef("", "zebra"), "zebra")], null, Ct);
        f.Files.Clock.Advance(TimeSpan.FromMinutes(1));
        await f.TagAsync("abra", "artist");
        f.Files.Clock.Advance(TimeSpan.FromMinutes(1));
        await f.Host.Tags.AddAsync([1, 2], [new TagRequest(new TagRef("", "mango"), "mango")], null, Ct);
        await f.ShowAsync();
        Assert.Equal(["abra", "mango", "zebra"], await f.NamesAsync());

        f.Tags.Filter = "bra";
        await f.SettledAsync();
        Assert.Equal(["abra", "zebra"], await f.NamesAsync());
        Assert.Equal(Format(Strings.TagsPageCount, 2), f.Tags.CountText);

        f.Tags.Filter = "artist:";
        await f.SettledAsync();
        Assert.Equal(["abra"], await f.NamesAsync());
        Assert.Equal(Strings.TagsPageCountOne, f.Tags.CountText);

        f.Tags.Filter = "qqq";
        await f.SettledAsync();
        Assert.True(f.Tags.IsEmpty);
        Assert.Equal(Strings.TagsPageNoMatch, f.Tags.EmptyText);

        f.Tags.Filter = "";
        f.Tags.SortIndex = (int)TagSort.Files;
        await f.SettledAsync();
        Assert.True(f.Tags.Descending);
        Assert.Equal(["mango", "zebra", "abra"], await f.NamesAsync());
        f.Tags.DirectionIndex = 1;
        await f.SettledAsync();
        Assert.Equal(["abra", "zebra", "mango"], await f.NamesAsync());

        f.Tags.SortIndex = (int)TagSort.Created;
        await f.SettledAsync();
        Assert.Equal(["mango", "abra", "zebra"], await f.NamesAsync());
        f.Tags.SortIndex = (int)TagSort.LastUsed;
        await f.SettledAsync();
        Assert.Equal(["mango", "zebra", "abra"], await f.NamesAsync());
        f.Tags.SortIndex = (int)TagSort.Name;
        await f.SettledAsync();
        Assert.False(f.Tags.Descending);
        Assert.Equal(["abra", "mango", "zebra"], await f.NamesAsync());
    }

    [AvaloniaFact]
    public async Task An_empty_library_says_there_are_no_tags()
    {
        await using var f = await OpenAsync();
        await f.ShowAsync();
        Assert.True(f.Tags.IsEmpty);
        Assert.Equal(Strings.TagsPageNoTags, f.Tags.EmptyText);
        Assert.Equal(Format(Strings.TagsPageCount, 0), f.Tags.CountText);
    }

    [AvaloniaFact]
    public async Task With_100_000_tags_rows_are_made_only_for_what_is_asked_and_stay_few()
    {
        await using var f = await OpenAsync();
        await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 100000)
                INSERT INTO tags(group_id, name, sort_key, display, created_at) SELECT 1, printf('t%06d', i), 't0' || char(48 + length(i)) || i, printf('t%06d', i), i FROM n
                """;
            return cmd.ExecuteNonQuery();
        }, Ct);
        await f.ShowAsync();
        Assert.Equal(100_000, f.Tags.Rows.Count);
        Assert.Equal(0, f.Tags.Rows.CachedCount);

        var first = f.Tags.Rows[0];
        var last = f.Tags.Rows[99_999];
        await UntilAsync(() => first.IsLoaded && last.IsLoaded);
        Assert.Equal(("t000001", "t100000"), (first.Name, last.Name));
        Assert.Equal(2, f.Tags.Rows.CachedCount);
        Assert.Same(first, f.Tags.Rows[0]);

        for (var i = 0; i < 5_000; i++) _ = f.Tags.Rows[i];
        Assert.InRange(f.Tags.Rows.CachedCount, 1, TagRowList.CacheSize);
        Assert.True(TagRowList.CacheSize <= 500);
    }

    [AvaloniaFact]
    public async Task The_list_follows_changes_made_elsewhere_and_keeps_the_selection()
    {
        await using var f = await OpenAsync();
        await SearchTestSupport.SeedAsync(f.Host, 1);
        await f.TagAsync("b");
        var d = await f.TagAsync("d");
        await f.ShowAsync();
        f.Tags.Selection.Select(1);
        var row = f.Tags.Rows[1];

        await f.TagAsync("a");
        await f.SettledAsync();
        Assert.Equal(["a", "b", "d"], await f.NamesAsync());
        Assert.Equal([2], f.Tags.Selection.SelectedIndexes);
        Assert.Same(row, f.Tags.Rows[2]);

        // The same ids in another order, or only new content: the rows are read again.
        await f.Host.Tags.AddAsync([1], [new TagRequest(new TagRef("", "d"), "d")], null, Ct);
        await f.SettledAsync();
        await UntilAsync(() => row.FilesText == "1", "the new count");
        Assert.Equal([2], f.Tags.Selection.SelectedIndexes);

        await f.Host.Tags.RenameAsync(d, new TagRequest(new TagRef("", "0d"), "0d"), false, Ct);
        await f.SettledAsync();
        Assert.Equal(["0d", "a", "b"], await f.NamesAsync());
        Assert.Equal([0], f.Tags.Selection.SelectedIndexes);

        await f.Host.Tags.DeleteAsync([d], Ct);
        await f.SettledAsync();
        Assert.Empty(f.Tags.Selection.SelectedIndexes);
        Assert.Equal(2, f.Tags.Rows.Count);
    }

    [AvaloniaFact]
    public async Task Changes_made_while_the_page_is_away_show_when_it_comes_back()
    {
        await using var f = await OpenAsync();
        await f.TagAsync("a");
        await f.ShowAsync();
        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "all");
        await f.TagAsync("b");
        await f.SettledAsync();
        Assert.Single(f.Tags.Rows);

        await f.ShowAsync();
        Assert.Equal(["a", "b"], await f.NamesAsync());
    }

    [AvaloniaFact]
    public async Task Opening_a_tag_searches_for_it_in_all_files()
    {
        await using var f = await OpenAsync();
        await SearchTestSupport.SeedAsync(f.Host, 3);
        await f.Host.Tags.AddAsync([2], [new TagRequest(new TagRef("artist", "w_lop"), "W lop")], null, Ct);
        await f.ShowAsync();

        f.Tags.Open(0);
        await f.SettledAsync();

        Assert.False(f.Page.IsTagsView);
        Assert.Equal("all", f.Page.SelectedView!.Key);
        Assert.Equal("artist:w_lop", f.Page.Search!.Text);
        await UntilAsync(() => f.Page.Grid!.Items.Count == 1, "the search");
        Assert.Equal(2, f.Page.Grid!.Items.IdAt(0));

        // The view is All files already: the search runs all the same.
        await f.TagAsync("none");
        await f.ShowAsync();
        f.Tags.Open(0);   // "none" sorts before "w_lop"
        await f.SettledAsync();
        Assert.Equal("none", f.Page.Search.Text);
        await UntilAsync(() => f.Page.Grid!.FoundNothing, "the second search");
    }

    [AvaloniaFact]
    public async Task Going_to_tags_and_back_keeps_the_search_and_the_selection()
    {
        await using var f = await OpenAsync();
        await SearchTestSupport.SeedAsync(f.Host, 3);
        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "all");
        await UntilAsync(() => f.Page.Grid!.Items.Count == 3, "the files");
        f.Page.Grid!.Selection.Select(1);
        var first = f.Page.Grid.Items[0];
        var searches = 0;
        f.Page.Search!.SearchRequested += _ => searches++;

        await f.ShowAsync();
        Assert.True(f.Page.IsTagsView);
        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "all");
        await f.SettledAsync();

        Assert.False(f.Page.IsTagsView);
        Assert.Equal(0, searches);
        Assert.Same(first, f.Page.Grid.Items[0]);
        Assert.Equal([1], f.Page.Grid.Selection.SelectedIndexes);
    }

    // ---- groups

    private static TagGroupViewModel Group(TagsPageFixture f, string display) => f.Groups.Groups.Single(g => g.Display == display);

    private static async Task SaveAsync(TagsPageFixture f)
    {
        await f.Groups.SaveAsync();
        await f.SettledAsync();
    }

    private static async Task UndoFromToastAsync(TagsPageFixture f)
    {
        var action = Assert.Single(f.Toasts.Shown[^1].Actions);
        Assert.Equal(Strings.ToastUndo, action.Label);
        await action.Run();
        await f.SettledAsync();
    }

    [AvaloniaFact]
    public async Task The_groups_are_listed_with_their_colours()
    {
        await using var f = await OpenAsync();
        await f.ShowAsync();
        Assert.Equal(["general:blue", "artist:red", "character:green", "series:purple", "meta:amber"],
            f.Groups.Groups.Select(g => $"{g.Display}:{g.ColorKey}"));
    }

    [AvaloniaFact]
    public async Task A_group_is_added_renamed_recoloured_and_deleted_each_with_an_undo()
    {
        await using var f = await OpenAsync();
        await f.ShowAsync();

        f.Groups.BeginAdd();
        Assert.True(f.Groups.IsEditing);
        Assert.True(f.Groups.IsAdding);
        f.Groups.EditName = "Studio";
        f.Groups.EditColor = "teal";
        await SaveAsync(f);
        Assert.False(f.Groups.IsEditing);
        Assert.Equal("teal", Group(f, "Studio").ColorKey);
        Assert.Equal(Format(Strings.TagsPageGroupAdded, "Studio"), f.Toasts.Shown[^1].Text);

        f.Groups.Edit(Group(f, "Studio"));
        Assert.Equal(("Studio", "teal", true, true), (f.Groups.EditName, f.Groups.EditColor, f.Groups.CanRename, f.Groups.CanDelete));
        f.Groups.EditName = "Studios";
        f.Groups.EditColor = "pink";
        await SaveAsync(f);
        Assert.Equal("pink", Group(f, "Studios").ColorKey);
        Assert.Equal(Format(Strings.TagsPageGroupChanged, "Studios"), f.Toasts.Shown[^1].Text);
        await UndoFromToastAsync(f);
        Assert.Equal("teal", Group(f, "Studio").ColorKey);

        f.Groups.Edit(Group(f, "Studio"));
        await f.Groups.DeleteAsync();
        await f.SettledAsync();
        Assert.Empty(f.Dialogs.Confirms);
        Assert.DoesNotContain(f.Groups.Groups, g => g.Display == "Studio");
        Assert.Equal(Format(Strings.TagsPageGroupDeleted, "Studio"), f.Toasts.Shown[^1].Text);
        await UndoFromToastAsync(f);
        Assert.Equal("teal", Group(f, "Studio").ColorKey);
        Assert.True(f.Page.Undo.CanUndo);
    }

    [AvaloniaFact]
    public async Task A_built_in_group_only_changes_its_colour()
    {
        await using var f = await OpenAsync();
        await f.TagAsync("wlop", "artist");
        await f.ShowAsync();
        var row = (await f.RowsAsync())[0];

        f.Groups.Edit(Group(f, "artist"));
        Assert.False(f.Groups.CanRename);
        Assert.False(f.Groups.CanDelete);
        await f.Groups.DeleteAsync();
        f.Groups.EditName = "painters";
        f.Groups.EditColor = "grey";
        await SaveAsync(f);

        Assert.Equal(("artist", "grey"), (Group(f, "artist").Display, Group(f, "artist").ColorKey));
        await UntilAsync(() => row.ColorKey == "grey", "the row's colour");
        Assert.Equal(5, f.Groups.Groups.Count);
    }

    [AvaloniaTheory]
    [InlineData("   ", "TagsPageGroupNeedsName")]
    [InlineData("rating", "TagsPageGroupReserved")]
    [InlineData("Artist", "TagsPageGroupTaken")]
    public async Task A_refused_group_name_says_why_and_stays_open(string name, string key)
    {
        await using var f = await OpenAsync();
        await f.ShowAsync();
        f.Groups.BeginAdd();
        f.Groups.EditName = name;
        await SaveAsync(f);

        Assert.True(f.Groups.IsEditing);
        Assert.Equal(Format(Strings.ResourceManager.GetString(key)!, name), f.Groups.Message);
        Assert.Equal(5, f.Groups.Groups.Count);
        Assert.False(f.Page.Undo.CanUndo);
    }

    [AvaloniaFact]
    public async Task A_group_named_like_existing_tags_asks_to_move_them()
    {
        await using var f = await OpenAsync();
        await f.TagAsync("re:zero");
        await f.TagAsync("re:make");
        await f.ShowAsync();
        f.Groups.BeginAdd();
        f.Groups.EditName = "re";

        f.Dialogs.ConfirmAnswer = false;
        await SaveAsync(f);
        var asked = Assert.Single(f.Dialogs.Confirms);
        Assert.Equal((Strings.TagsPageMoveTagsTitle, Format(Strings.TagsPageMoveTagsMany, 2, "re"), Strings.TagsPageMoveTagsConfirm), asked);
        Assert.True(f.Dialogs.LastCancelByDefault);
        Assert.Equal(5, f.Groups.Groups.Count);

        f.Dialogs.ConfirmAnswer = true;
        await SaveAsync(f);
        Assert.Equal(6, f.Groups.Groups.Count);
        Assert.Equal(["make", "zero"], await f.NamesAsync());
        Assert.All(await f.RowsAsync(), r => Assert.Equal("re", r.GroupText));
        await UndoFromToastAsync(f);
        Assert.Equal(["re:make", "re:zero"], await f.NamesAsync());
    }

    [AvaloniaFact]
    public async Task Deleting_a_group_with_colliding_names_asks_to_merge_them()
    {
        await using var f = await OpenAsync();
        await SearchTestSupport.SeedAsync(f.Host, 2);
        await f.Host.Tags.AddGroupAsync("studio", "teal", false, Ct);
        await f.Host.Tags.AddAsync([1], [new TagRequest(new TagRef("studio", "trigger"), "trigger")], null, Ct);
        await f.Host.Tags.AddAsync([2], [new TagRequest(new TagRef("", "trigger"), "trigger")], null, Ct);
        await f.ShowAsync();
        f.Groups.Edit(Group(f, "studio"));

        f.Dialogs.ConfirmAnswer = false;
        await f.Groups.DeleteAsync();
        await f.SettledAsync();
        var asked = Assert.Single(f.Dialogs.Confirms);
        Assert.Equal((Strings.TagsPageMergeTitle, Format(Strings.TagsPageMergeOne, "studio"), Strings.TagsPageMergeConfirm), asked);
        Assert.True(f.Dialogs.LastCancelByDefault);   // Enter never merges
        Assert.Equal(2, f.Tags.Rows.Count);
        Assert.Equal(6, f.Groups.Groups.Count);

        f.Dialogs.ConfirmAnswer = true;
        await f.Groups.DeleteAsync();
        await f.SettledAsync();
        Assert.Equal(["trigger"], await f.NamesAsync());
        Assert.Equal("2", f.Tags.Rows[0].FilesText);
        Assert.Equal(5, f.Groups.Groups.Count);
        await UndoFromToastAsync(f);
        Assert.Equal(2, f.Tags.Rows.Count);
    }

    [AvaloniaFact]
    public async Task A_merge_too_large_to_undo_says_so_first_and_cancels_by_default()
    {
        await using var f = await OpenAsync();
        await SearchTestSupport.SeedAsync(f.Host, 2);
        await f.Host.Tags.AddGroupAsync("studio", "teal", false, Ct);
        await f.Host.Tags.AddAsync([1, 2], [new TagRequest(new TagRef("studio", "trigger"), "trigger")], null, Ct);
        await f.TagAsync("trigger");
        await f.ShowAsync();
        f.Groups.UndoFits = bytes => bytes < 100;   // 2 rows of a merge are 128
        f.Groups.Edit(Group(f, "studio"));

        await f.Groups.DeleteAsync();
        await f.SettledAsync();

        var asked = Assert.Single(f.Dialogs.Confirms);
        Assert.Equal(Format(Strings.TagsPageMergeOne, "studio") + " " + Strings.TagsPageTooLargeToUndo, asked.Message);
        Assert.True(f.Dialogs.LastCancelByDefault);
        Assert.Equal(5, f.Groups.Groups.Count);
    }

    [AvaloniaFact]
    public async Task A_delete_that_would_merge_more_than_was_said_asks_again()
    {
        await using var f = await OpenAsync();
        await f.Host.Tags.AddGroupAsync("studio", "teal", false, Ct);
        await f.TagAsync("trigger", "studio");
        await f.TagAsync("trigger");
        await f.TagAsync("bones", "studio");
        await f.ShowAsync();
        f.Groups.Edit(Group(f, "studio"));
        f.Dialogs.Confirm = async () =>
        {
            if (f.Dialogs.Confirms.Count > 1) return false;
            await f.TagAsync("bones");   // another name collides while the question is open
            return true;
        };

        await f.Groups.DeleteAsync();
        await f.SettledAsync();

        Assert.Equal(
            [Format(Strings.TagsPageMergeOne, "studio"), Strings.TagsChangedMeanwhile + " " + Format(Strings.TagsPageMergeMany, "studio", 2)],
            f.Dialogs.Confirms.Select(c => c.Message));
        Assert.Equal(6, f.Groups.Groups.Count);
        Assert.Equal(4, f.Tags.Rows.Count);
        Assert.False(f.Page.Undo.CanUndo);
    }

    [AvaloniaFact]
    public async Task A_merge_that_grew_too_large_to_undo_while_asking_is_asked_again()
    {
        await using var f = await OpenAsync();
        await SearchTestSupport.SeedAsync(f.Host, 2);
        await f.Host.Tags.AddGroupAsync("studio", "teal", false, Ct);
        await f.Host.Tags.AddAsync([1], [new TagRequest(new TagRef("studio", "trigger"), "trigger")], null, Ct);
        await f.TagAsync("trigger");
        await f.ShowAsync();
        f.Groups.UndoFits = bytes => bytes < 100;   // one row of a merge is 64
        f.Groups.Edit(Group(f, "studio"));
        f.Dialogs.Confirm = async () =>
        {
            if (f.Dialogs.Confirms.Count > 1) return false;
            await f.Host.Tags.AddAsync([2], [new TagRequest(new TagRef("studio", "trigger"), "trigger")], null, Ct);
            return true;
        };

        await f.Groups.DeleteAsync();
        await f.SettledAsync();

        Assert.Equal(2, f.Dialogs.Confirms.Count);
        Assert.EndsWith(Strings.TagsPageTooLargeToUndo, f.Dialogs.Confirms[1].Message, StringComparison.Ordinal);
        Assert.Equal(6, f.Groups.Groups.Count);
    }

    [AvaloniaFact]
    public async Task A_group_that_would_move_more_tags_than_was_said_asks_again()
    {
        await using var f = await OpenAsync();
        await f.TagAsync("re:zero");
        await f.ShowAsync();
        f.Groups.BeginAdd();
        f.Groups.EditName = "re";
        f.Dialogs.Confirm = async () =>
        {
            if (f.Dialogs.Confirms.Count > 1) return false;
            await f.TagAsync("re:make");
            return true;
        };

        await SaveAsync(f);

        Assert.Equal(
            [Format(Strings.TagsPageMoveTagsOne, "re"), Strings.TagsChangedMeanwhile + " " + Format(Strings.TagsPageMoveTagsMany, 2, "re")],
            f.Dialogs.Confirms.Select(c => c.Message));
        Assert.Equal(5, f.Groups.Groups.Count);
    }

    [AvaloniaFact]
    public async Task A_second_press_while_a_group_change_runs_does_nothing()
    {
        await using var f = await OpenAsync();
        await f.TagAsync("re:zero");
        await f.ShowAsync();
        var answer = new TaskCompletionSource<bool>();
        f.Dialogs.Confirm = () => answer.Task;
        f.Groups.BeginAdd();
        f.Groups.EditName = "re";
        var first = f.Groups.SaveAsync();
        await UntilAsync(() => f.Dialogs.Confirms.Count == 1, "the question");

        await f.Groups.SaveAsync();
        answer.SetResult(true);
        await first;
        await f.SettledAsync();

        Assert.Single(f.Dialogs.Confirms);
        Assert.Equal(6, f.Groups.Groups.Count);
    }

    [AvaloniaFact]
    public async Task After_closing_nothing_is_read_or_changed()
    {
        await using var f = await OpenAsync();
        await f.TagAsync("a");
        await f.ShowAsync();
        var answer = new TaskCompletionSource<bool>();
        f.Dialogs.Confirm = () => answer.Task;
        await f.TagAsync("re:zero");
        await f.SettledAsync();
        f.Groups.BeginAdd();
        f.Groups.EditName = "re";
        var waiting = f.Groups.SaveAsync();
        await UntilAsync(() => f.Dialogs.Confirms.Count == 1, "the question");

        await f.Tags.CloseAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);   // an open question must not hold the close
        answer.SetResult(true);
        await waiting;
        await f.TagAsync("b");
        f.Tags.Filter = "b";
        await f.SettledAsync();

        Assert.Equal(2, f.Tags.Rows.Count);
        Assert.Equal(["general", "artist", "character", "series", "meta"], f.Host.Tags.Groups.Select(g => g.Display));
    }
}

/// <summary>The banner of a library whose tag rules form a loop, through the shell.</summary>
public class TagRulesBannerTests
{
    [AvaloniaFact]
    public async Task Looping_rules_have_their_own_banner_until_one_rule_is_removed()
    {
        using var f = new HostFixture();
        using var tmp = new TempDir();
        long a, b;
        await using (var first = await f.OpenAsync(create: true))
        {
            (a, b) = (TagSeed.Tag(first.Session.Db, "a"), TagSeed.Tag(first.Session.Db, "b"));
            TagSeed.Parent(first.Session.Db, a, b);
            TagSeed.Parent(first.Session.Db, b, a);
        }

        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), f.Platform());
        LibraryHost? host = null;
        shell.OpenForTests = async (r, p, ct) => host = await LibraryHost.OpenAsync(r, f.Platform(), p, ct, f.Options());
        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
        await UntilAsync(() => shell.Banners.Any(x => x.Text == Strings.BannerTagRulesLoop), "the banner");
        var banner = shell.Banners.Single(x => x.Text == Strings.BannerTagRulesLoop);
        Assert.Empty(banner.Actions);
        Assert.False(banner.Dismissable);
        Assert.True(banner.IsWarning);

        await host!.Tags.RemoveParentAsync(b, a, TestContext.Current.CancellationToken);
        await UntilAsync(() => !shell.Banners.Contains(banner), "the banner to go");

        var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
        Assert.False(page.TagsPage!.IsClosed);
        await shell.CloseLibraryAsync();
        Assert.True(page.TagsPage.IsClosed);
    }

    [AvaloniaFact]
    public async Task A_tag_files_have_through_a_rule_shows_those_files_in_the_list_and_the_suggestions()
    {
        await using var f = await TagsPageFixture.OpenAsync();
        var tag = await f.TagAsync("parent");
        var child = await f.TagAsync("child");
        await f.Host.Tags.AddParentAsync(child, tag, TestContext.Current.CancellationToken);
        await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"UPDATE tags SET match_count = 5 WHERE id = {tag}";
            return cmd.ExecuteNonQuery();
        }, TestContext.Current.CancellationToken);

        await f.ShowAsync();
        var row = (await f.RowsAsync()).Single(r => r.Name == "parent");
        var suggestion = Assert.Single(await new LibraryTagSource(f.Host.Suggest, f.Host.Tags)
            .SuggestAsync("parent", 5, TestContext.Current.CancellationToken));

        Assert.Equal("5", row.FilesText);
        Assert.Contains("5 files", row.AccessibleName);
        Assert.Equal(5, suggestion.FileCount);
    }
}
