using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.Core.Tags;
using static Curio.App.Tests.TagFixture;

namespace Curio.App.Tests;

public class TagPanelViewModelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task One_file_lists_tags_by_group_then_name_with_their_file_counts()
    {
        await using var f = await TagFixture.OpenAsync(3);
        await f.GiveAsync(f.Files, Tag("sky"));
        await f.GiveAsync([f.Files[0]], Tag("cloud"), Tag("saber", "character"), Tag("wlop", "artist"));

        await f.ShowAsync(f.Files[0]);

        Assert.Equal(["[general]", "cloud 1", "sky 3", "[artist]", "wlop 1", "[character]", "saber 1"], f.Lines());
        Assert.Equal("sky, general, 3 files", f.Item("sky").Row.AccessibleName);
        Assert.True(f.Item("sky").Row.CanRemove);
        Assert.False(f.Item("sky").Row.CanAddToAll);
        Assert.True(f.Panel.CanEdit);
        Assert.False(f.Panel.HasNoTags);
    }

    [AvaloniaFact]
    public async Task Tags_with_numbers_are_listed_in_the_order_of_the_numbers()
    {
        await using var f = await TagFixture.OpenAsync(1);
        await f.GiveAsync(f.Files, Tag("zz200"), Tag("zz20"), Tag("zz3"), new Curio.Data.Tags.TagRequest(new Curio.Core.Tags.TagRef("", "zz19"), "Zz19"), Tag("zz2"));

        await f.ShowAsync(f.Files[0]);

        Assert.Equal(["[general]", "zz2 1", "zz3 1", "Zz19 1", "zz20 1", "zz200 1"], f.Lines());
    }

    [AvaloniaFact]
    public async Task A_tag_that_only_a_rule_adds_is_dimmed_names_its_source_and_has_no_remove()
    {
        await using var f = await TagFixture.OpenAsync(2);
        await f.GiveAsync([f.Files[0]], Tag("saber", "character"));
        var fate = await f.EnsureAsync("fate", "series");
        await f.Host.Tags.AddParentAsync(f.Id("saber"), fate, Ct);
        f.Sql($"UPDATE tags SET match_count = 7 WHERE id = {fate}");

        await f.ShowAsync(f.Files[0]);

        var row = f.Item("fate").Row;
        Assert.Equal("7", row.CountText);                  // the count that includes what rules bring
        Assert.Equal("from saber", row.Note);
        Assert.True(row.IsDimmed);
        Assert.False(row.CanRemove);
        Assert.Equal("fate, series, 7 files, from saber", row.AccessibleName);
        Assert.False(f.Item("saber").Row.IsDimmed);
    }

    [AvaloniaFact]
    public async Task A_parent_without_a_match_count_shows_no_count_rather_than_a_wrong_one()
    {
        await using var f = await TagFixture.OpenAsync(1);
        await f.GiveAsync(f.Files, Tag("saber", "character"));
        await f.Host.Tags.AddParentAsync(f.Id("saber"), await f.EnsureAsync("fate", "series"), Ct);

        await f.ShowAsync(f.Files[0]);

        Assert.Equal("", f.Item("fate").Row.CountText);
        Assert.Equal("fate, series, from saber", f.Item("fate").Row.AccessibleName);
        Assert.Equal("1", f.Item("saber").Row.CountText);      // no child or synonym: its own files are all of them
    }

    [AvaloniaFact]
    public async Task Several_files_say_all_or_how_many_and_offer_add_to_all_and_remove()
    {
        await using var f = await TagFixture.OpenAsync(3);
        await f.GiveAsync(f.Files, Tag("sky"));
        await f.GiveAsync([f.Files[0], f.Files[1]], Tag("saber", "character"));
        await f.Host.Tags.AddParentAsync(f.Id("saber"), await f.EnsureAsync("fate", "series"), Ct);

        await f.ShowAsync(f.Files);

        Assert.Equal(["[general]", "sky all 3", "[character]", "saber 2 of 3", "[series]", "fate 2 of 3 | from rules"], f.Lines());
        Assert.False(f.Item("sky").Row.CanAddToAll);
        Assert.True(f.Item("saber").Row.CanAddToAll);
        Assert.True(f.Item("saber").Row.CanRemove);
        Assert.False(f.Item("fate").Row.CanRemove);

        f.Item("saber").AddToAll.Execute(null);
        await f.SettleAsync();
        Assert.Equal("saber all 3", f.Lines()[3]);
        Assert.Equal("fate all 3 | from rules", f.Lines()[5]);

        f.Item("saber").Remove.Execute(null);
        await f.SettleAsync();
        Assert.Equal(["[general]", "sky all 3"], f.Lines());
    }

    [AvaloniaFact]
    public async Task Removing_a_tag_that_a_rule_still_adds_leaves_it_dimmed()
    {
        await using var f = await TagFixture.OpenAsync(1);
        await f.GiveAsync(f.Files, Tag("saber", "character"), Tag("fate", "series"));
        await f.Host.Tags.AddParentAsync(f.Id("saber"), f.Id("fate"), Ct);
        await f.ShowAsync(f.Files[0]);
        Assert.False(f.Item("fate").Row.IsDimmed);

        f.Item("fate").Remove.Execute(null);
        await f.SettleAsync();

        var row = f.Item("fate").Row;
        Assert.True(row.IsDimmed);
        Assert.False(row.CanRemove);
        Assert.Equal("from saber", row.Note);
    }

    [AvaloniaFact]
    public async Task The_rating_picker_shows_the_rating_or_mixed_and_a_choice_sets_all()
    {
        await using var f = await TagFixture.OpenAsync(2);
        Assert.Equal(["Not rated", "General", "Sensitive", "Questionable", "Explicit"], f.Panel.Ratings.Select(r => r.Text));
        await f.ShowAsync(f.Files);
        Assert.Equal("Not rated", f.Panel.Rating?.Text);

        f.Sql($"UPDATE files SET rating = 3 WHERE id = {f.Files[0]}");
        f.Panel.Show([f.Files[0]], false);
        await f.SettleAsync();
        Assert.Equal("Explicit", f.Panel.Rating?.Text);

        await f.ShowAsync(f.Files);
        Assert.Null(f.Panel.Rating);        // mixed

        f.Panel.Rating = f.Panel.Ratings[2];
        await f.SettleAsync();
        Assert.Equal(["1", "1"], f.Query("SELECT rating FROM files ORDER BY id"));
        Assert.Equal("Sensitive", f.Panel.Rating?.Text);
        Assert.Equal("Changed the rating of 2 files.", Assert.Single(f.Toasts.Shown).Text);
    }

    [AvaloniaFact]
    public async Task A_failed_write_says_why_and_the_panel_reads_the_true_state()
    {
        await using var f = await TagFixture.OpenAsync(1);
        await f.GiveAsync(f.Files, Tag("sky"));
        await f.ShowAsync(f.Files[0]);
        f.Sql("CREATE TRIGGER no_delete BEFORE DELETE ON file_tags BEGIN SELECT RAISE(ABORT, 'the disk is full'); END");
        f.Sql("CREATE TRIGGER no_rating BEFORE UPDATE OF rating ON files BEGIN SELECT RAISE(ABORT, 'the disk is full'); END");

        f.Item("sky").Remove.Execute(null);
        await f.SettleAsync();

        var toast = Assert.Single(f.Toasts.Shown);
        Assert.StartsWith("The change could not be saved: ", toast.Text);
        Assert.Contains("the disk is full", toast.Text);
        Assert.Empty(toast.Actions);
        Assert.Equal(["[general]", "sky 1"], f.Lines());

        f.Panel.Rating = f.Panel.Ratings[1];
        await f.SettleAsync();
        Assert.Equal("Not rated", f.Panel.Rating?.Text);
    }

    [AvaloniaFact]
    public async Task The_old_list_stays_until_the_new_one_is_read()
    {
        await using var f = await TagFixture.OpenAsync(1);
        await f.GiveAsync(f.Files, Tag("sky"));
        await f.ShowAsync(f.Files[0]);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Panel.Counting = _ => release.Task;
        var states = new List<int>();
        f.Panel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TagPanelViewModel.Entries)) states.Add(f.Panel.Entries.Count);
        };

        var edit = f.Edits.AddAsync(f.Files, [Tag("sea")]);
        await f.PumpAsync(() => edit.IsCompleted);
        Assert.Equal(["[general]", "sky 1"], f.Lines());
        release.SetResult();
        await f.SettleAsync();

        Assert.Equal(["[general]", "sea 1", "sky 1"], f.Lines());
        Assert.Equal([3], states);       // never empty on the way
    }

    [AvaloniaFact]
    public async Task Above_5000_files_it_says_counting_and_a_new_selection_stops_the_count()
    {
        await using var f = await TagFixture.OpenAsync(1);
        await f.GiveAsync(f.Files, Tag("sky"));
        await f.ShowAsync(f.Files[0]);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken counting = default;
        f.Panel.Counting = async ct =>
        {
            counting = ct;
            await held.Task.WaitAsync(ct);
        };
        long[] many = [.. Enumerable.Range(1, TagPanelViewModel.CountingAbove + 1).Select(i => (long)i)];

        f.Panel.Show(many, false);

        Assert.True(f.Panel.IsCounting);
        Assert.Empty(f.Panel.Entries);
        await f.PumpAsync(() => counting.CanBeCanceled, "the count");
        f.Panel.Counting = null;
        await f.ShowAsync(f.Files[0]);
        Assert.True(counting.IsCancellationRequested);
        Assert.False(f.Panel.IsCounting);
        Assert.Equal(["[general]", "sky 1"], f.Lines());

        f.Panel.Show(many, false);
        await f.SettleAsync();
        Assert.False(f.Panel.IsCounting);
        Assert.Equal(["[general]", "sky all 1"], f.Lines());   // of the files that exist
    }

    [AvaloniaFact]
    public async Task In_the_trash_it_is_read_only()
    {
        await using var f = await TagFixture.OpenAsync(2);
        await f.GiveAsync([f.Files[0]], Tag("sky"));

        f.Panel.Show(f.Files, readOnly: true);
        await f.SettleAsync();

        Assert.False(f.Panel.CanEdit);
        Assert.True(f.Panel.ShowTrashNote);
        var row = f.Item("sky").Row;
        Assert.False(row.CanRemove);
        Assert.False(row.CanAddToAll);
        Assert.False(row.CanEdit);
        f.Panel.Rating = f.Panel.Ratings[1];
        f.Item("sky").Remove.Execute(null);
        f.Item("sky").AddToAll.Execute(null);
        await f.SettleAsync();
        Assert.Empty(f.Done);
    }

    [AvaloniaFact]
    public async Task A_button_of_a_list_of_other_files_does_nothing()
    {
        await using var f = await TagFixture.OpenAsync(2);
        await f.GiveAsync(f.Files, Tag("sky"));
        await f.ShowAsync(f.Files[0]);
        var old = f.Item("sky");
        f.Panel.Show([f.Files[1]], false);   // not read yet

        old.Remove.Execute(null);
        await f.SettleAsync();

        Assert.Empty(f.Done);
        Assert.Equal(["2"], f.Query("SELECT count(*) FROM file_tags"));
    }

    [AvaloniaFact]
    public async Task The_box_adds_to_the_files_selected_at_the_key_press()
    {
        await using var f = await TagFixture.OpenAsync(2);
        await f.ShowAsync(f.Files[0]);

        f.Panel.Box.Text = "sea";
        f.Panel.Box.SubmitCommand.Execute(null);
        f.Panel.Show([f.Files[1]], false);   // the selection moves while the name is looked up
        await f.PumpAsync(() => f.Done.Count == 1, "the edit");

        Assert.Equal([f.Files[0]], f.Done[0].Files);
        Assert.Equal("", f.Panel.Box.Text);
    }

    [AvaloniaFact]
    public async Task The_menu_raises_search_and_actions()
    {
        await using var f = await TagFixture.OpenAsync(1);
        await f.GiveAsync(f.Files, Tag("sky"));
        await f.ShowAsync(f.Files[0]);
        var clicks = new List<(TagRef, TagClick)>();
        var asked = new List<(long, TagAction)>();
        f.Panel.TagClicked += (t, c) => clicks.Add((t, c));
        f.Panel.TagActionAsked += (id, a) => asked.Add((id, a));
        var sky = f.Item("sky");

        sky.Search.Execute(null);
        sky.AddToSearch.Execute(null);
        sky.Exclude.Execute(null);
        sky.Rename.Execute(null);
        sky.AddSynonym.Execute(null);
        sky.AddParent.Execute(null);

        var tag = new TagRef("", "sky");
        Assert.Equal([(tag, TagClick.Search), (tag, TagClick.AddToSearch), (tag, TagClick.Exclude)], clicks);
        var id = f.Id("sky");
        Assert.Equal([(id, TagAction.Rename), (id, TagAction.AddSynonym), (id, TagAction.AddParent)], asked);
    }

    [AvaloniaFact]
    public async Task A_change_made_elsewhere_shows()
    {
        await using var f = await TagFixture.OpenAsync(1);
        await f.ShowAsync(f.Files[0]);
        Assert.True(f.Panel.HasNoTags);

        await f.GiveAsync(f.Files, Tag("sky"));
        await f.SettleAsync();

        Assert.Equal(["[general]", "sky 1"], f.Lines());
    }

    [AvaloniaTheory]
    [InlineData("load")]
    [InlineData("count")]
    public async Task Closing_during_a_reading_neither_hangs_nor_shows_it(string what)
    {
        await using var f = await TagFixture.OpenAsync(1);
        await f.GiveAsync(f.Files, Tag("sky"));
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Panel.Counting = ct => held.Task.WaitAsync(ct);
        long[] files = what == "load" ? [f.Files[0]] : [.. Enumerable.Range(1, 6_000).Select(i => (long)i)];
        f.Panel.Show(files, false);

        var closing = f.Panel.CloseAsync();
        await f.PumpAsync(() => closing.IsCompleted, "closing");

        Assert.Empty(f.Panel.Entries);
        f.Panel.Show([f.Files[0]], false);
        await f.GiveAsync(f.Files, Tag("late"));
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(f.Panel.Entries);
        held.SetResult();
    }

    [AvaloniaFact]
    public async Task The_picker_says_mixed_only_when_it_is_known_to_be()
    {
        await using var f = await TagFixture.OpenAsync(2);
        Assert.Equal("", f.Panel.RatingPlaceholder);
        f.Sql($"UPDATE files SET rating = 3 WHERE id = {f.Files[0]}");
        await f.ShowAsync(f.Files);
        Assert.Equal("Mixed", f.Panel.RatingPlaceholder, ignoreCase: true);
        Assert.Equal(Strings.RatingMixed, f.Panel.RatingPlaceholder);

        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Panel.Counting = ct => held.Task.WaitAsync(ct);
        f.Panel.Show([.. Enumerable.Range(1, TagPanelViewModel.CountingAbove + 1).Select(i => (long)i)], false);
        Assert.Equal("", f.Panel.RatingPlaceholder);           // counting
        f.Panel.Counting = null;
        await f.ShowAsync(f.Files);

        f.Panel.Counting = _ => Task.FromException(new InvalidOperationException("boom"));
        f.Panel.Show([f.Files[0]], false);
        await f.SettleAsync();
        Assert.True(f.Panel.HasFailed);
        Assert.Equal("", f.Panel.RatingPlaceholder);
    }

    [AvaloniaFact]
    public async Task A_tag_given_to_some_and_brought_to_others_says_partly_from_rules()
    {
        await using var f = await TagFixture.OpenAsync(3);
        await f.GiveAsync([f.Files[0], f.Files[1]], Tag("saber", "character"));
        await f.GiveAsync([f.Files[0]], Tag("fate", "series"));
        await f.Host.Tags.AddParentAsync(f.Id("saber"), f.Id("fate"), Ct);

        await f.ShowAsync(f.Files[0], f.Files[1]);

        Assert.Equal("partly from rules", f.Item("fate").Row.Note);
        Assert.EndsWith("partly from rules", f.Item("fate").Row.AccessibleName);
        Assert.False(f.Item("fate").Row.IsDimmed);
        Assert.Null(f.Item("saber").Row.Note);
    }

    [AvaloniaFact]
    public async Task Counts_written_later_are_read_again_until_the_library_closes()
    {
        await using var f = await TagFixture.OpenAsync(1);
        await f.GiveAsync(f.Files, Tag("saber", "character"));
        var fate = await f.EnsureAsync("fate", "series");
        await f.Host.Tags.AddParentAsync(f.Id("saber"), fate, Ct);
        await f.ShowAsync(f.Files[0]);
        Assert.Equal("", f.Item("fate").Row.CountText);

        await f.Host.Matches.StartAsync(_ => Task.CompletedTask, Ct);
        await f.PumpAsync(() => f.Item("fate").Row.CountText == "1", "the count");

        var closing = f.Panel.CloseAsync();
        await f.PumpAsync(() => closing.IsCompleted, "closing");
        var reads = 0;
        f.Panel.Counting = _ => { reads++; return Task.CompletedTask; };
        f.Host.Matches.NoteAll();
        await f.Host.Matches.WhenIdle;
        await f.SettleAsync();
        Assert.Equal(0, reads);
    }
}
