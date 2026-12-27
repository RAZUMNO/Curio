using Avalonia.Headless.XUnit;
using Curio.App.Services;
using Curio.Core.Tags;
using static Curio.App.Tests.TagFixture;

namespace Curio.App.Tests;

public class TagEditsTests
{
    [AvaloniaFact]
    public async Task An_edit_is_a_step_and_only_several_files_say_so()
    {
        await using var f = await TagFixture.OpenAsync(3);

        await f.Edits.AddAsync([f.Files[0]], [Tag("sky")]);
        await f.SettleAsync();
        Assert.Empty(f.Toasts.Shown);
        Assert.True(f.Undo.CanUndo);

        await f.Edits.AddAsync(f.Files, [Tag("sea")]);
        await f.SettleAsync();
        var toast = Assert.Single(f.Toasts.Shown);
        Assert.Equal("Added tags to 3 files.", toast.Text);
        var action = Assert.Single(toast.Actions);
        Assert.Equal("Undo", action.Label);

        var undo = action.Run();
        await f.PumpAsync(() => undo.IsCompleted);
        Assert.Equal(["1"], f.Query("SELECT count(*) FROM file_tags"));
    }

    [AvaloniaTheory]
    [InlineData(true, 1, "Archived 1 file.")]
    [InlineData(true, 3, "Archived 3 files.")]
    [InlineData(false, 1, "Returned 1 file to the Inbox.")]
    public async Task Archiving_always_says_so_with_undo(bool archived, int count, string expected)
    {
        await using var f = await TagFixture.OpenAsync(count);
        if (!archived) f.Sql("UPDATE files SET status = 'archived'");

        await f.Edits.ArchiveAsync(f.Files, archived);
        await f.SettleAsync();

        var toast = Assert.Single(f.Toasts.Shown);
        Assert.Equal(expected, toast.Text);
        Assert.Single(toast.Actions);
    }

    [AvaloniaFact]
    public async Task Removing_and_rating_several_files_name_what_changed()
    {
        await using var f = await TagFixture.OpenAsync(2);
        await f.GiveAsync(f.Files, Tag("sky"));

        await f.Edits.RemoveAsync(f.Files, [f.Id("sky")]);
        await f.Edits.RateAsync(f.Files, FileRating.Explicit);
        await f.SettleAsync();

        Assert.Equal(["Removed tags from 2 files.", "Changed the rating of 2 files."], f.Toasts.Shown.Select(t => t.Text));
        Assert.Equal(["3", "3"], f.Query("SELECT rating FROM files"));
    }

    [AvaloniaFact]
    public async Task A_new_offer_withdraws_the_one_before_and_an_undo_withdraws_its_own()
    {
        await using var f = await TagFixture.OpenAsync(2);
        await f.Edits.AddAsync(f.Files, [Tag("a")]);
        await f.Edits.AddAsync(f.Files, [Tag("b")]);
        await f.SettleAsync();
        var toasts = f.Toasts.Shown;
        Assert.False(f.Toasts.IsPending(toasts[0]));
        Assert.True(f.Toasts.IsPending(toasts[1]));

        var undo = f.Undo.UndoAsync(TestContext.Current.CancellationToken);   // Ctrl+Z
        await f.PumpAsync(() => undo.IsCompleted);

        Assert.False(f.Toasts.IsPending(toasts[1]));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_step_too_large_to_keep_asks_first(bool go)
    {
        await using var f = await TagFixture.OpenAsync(3, undoBytes: 64);
        f.Dialogs.ConfirmAnswer = go;

        await f.Edits.AddAsync(f.Files, [Tag("sky")]);
        await f.SettleAsync();

        var asked = Assert.Single(f.Dialogs.Confirms);
        Assert.Equal((true, true), (f.Dialogs.LastCancelByDefault, f.Dialogs.LastDanger));
        Assert.Equal("This can't be undone. Continue?", asked.Message);
        Assert.Equal([go ? "3" : "0"], f.Query("SELECT count(*) FROM file_tags"));
        Assert.False(f.Undo.CanUndo);
        Assert.Single(f.Done);
        if (go) Assert.Empty(Assert.Single(f.Toasts.Shown).Actions);
        else Assert.Empty(f.Toasts.Shown);
    }

    [AvaloniaFact]
    public async Task A_failure_after_a_part_was_saved_keeps_its_undo()
    {
        await using var f = await TagFixture.OpenAsync(6_000);
        f.Sql($"CREATE TRIGGER full BEFORE INSERT ON file_tags WHEN new.file_id > {f.Files[5_500]} BEGIN SELECT RAISE(ABORT, 'the disk is full'); END");

        var edit = f.Edits.AddAsync(f.Files, [Tag("sky")]);
        await f.PumpAsync(() => edit.IsCompleted);

        var toast = Assert.Single(f.Toasts.Shown);
        Assert.StartsWith("Only part of the change was saved: ", toast.Text);
        Assert.Contains("the disk is full", toast.Text);
        Assert.Equal(["5000"], f.Query("SELECT count(*) FROM file_tags"));
        var undo = Assert.Single(toast.Actions).Run();
        await f.PumpAsync(() => undo.IsCompleted);
        Assert.Equal(["0"], f.Query("SELECT count(*) FROM file_tags"));
    }

    [AvaloniaFact]
    public async Task A_large_edit_shows_its_progress_and_can_be_cancelled()
    {
        await using var f = await TagFixture.OpenAsync(12_000);
        var texts = new List<string?>();
        f.Edits.ActivityChanged += () => texts.Add(f.Edits.ActivityText);
        using var hold = new ManualResetEventSlim();
        var written = false;
        f.Edits.Progressed = done =>
        {
            Volatile.Write(ref written, true);
            hold.Wait(TestContext.Current.CancellationToken);
        };

        var edit = f.Edits.AddAsync(f.Files, [Tag("sky")]);
        Assert.Equal("Tagging 0 of 12,000 files", f.Edits.ActivityText);
        await f.PumpAsync(() => Volatile.Read(ref written), "the first transaction");
        f.Edits.Cancel();
        hold.Set();
        await f.PumpAsync(() => edit.IsCompleted);

        Assert.Null(f.Edits.ActivityText);
        var toast = Assert.Single(f.Toasts.Shown);
        Assert.Equal("Stopped. 5,000 files were changed.", toast.Text);
        Assert.Single(toast.Actions);
        Assert.Equal(["5000"], f.Query("SELECT count(*) FROM file_tags"));
        Assert.Null(texts[^1]);
    }

    [AvaloniaFact]
    public async Task Ctrl_z_during_an_edit_undoes_that_edit()
    {
        await using var f = await TagFixture.OpenAsync(2);
        await f.Edits.AddAsync(f.Files, [Tag("older")]);
        await f.SettleAsync();

        var edit = f.Edits.AddAsync(f.Files, [Tag("newer")]);
        Assert.True(f.Edits.UndoRunning());
        await f.PumpAsync(() => edit.IsCompleted);

        Assert.Equal(["older", "older"], f.Query("SELECT t.name FROM file_tags ft JOIN tags t ON t.id = ft.tag_id"));
        Assert.Single(f.Toasts.Shown);      // no offer for what was undone
    }

    [AvaloniaFact]
    public async Task Closing_cancels_a_running_edit_and_says_nothing()
    {
        await using var f = await TagFixture.OpenAsync(12_000);
        using var hold = new ManualResetEventSlim();
        f.Edits.Progressed = _ => hold.Wait(TestContext.Current.CancellationToken);
        var edit = f.Edits.AddAsync(f.Files, [Tag("sky")]);
        var queued = f.Edits.AddAsync(f.Files, [Tag("sea")]);
        await f.PumpAsync(() => f.Query("SELECT count(*) FROM file_tags")[0] != "0");

        var closing = f.Edits.CloseAsync();
        Assert.Null(f.Edits.ActivityText);
        hold.Set();
        await f.PumpAsync(() => closing.IsCompleted && edit.IsCompleted && queued.IsCompleted);

        Assert.Equal(["5000"], f.Query("SELECT count(*) FROM file_tags"));   // the second never ran
        Assert.Empty(f.Toasts.Shown);
        Assert.Empty(f.Done);
        await f.Edits.AddAsync(f.Files, [Tag("late")]);
        Assert.Equal(["5000"], f.Query("SELECT count(*) FROM file_tags"));
    }

    [AvaloniaFact]
    public async Task A_second_ctrl_z_during_an_edit_undoes_nothing_older()
    {
        await using var f = await TagFixture.OpenAsync(2);
        await f.Edits.AddAsync(f.Files, [Tag("older")]);
        await f.SettleAsync();

        var edit = f.Edits.AddAsync(f.Files, [Tag("newer")]);
        Assert.True(f.Edits.UndoRunning());
        Assert.Equal("Undoing when this step ends", f.Edits.ActivityText);   // also for a small edit
        Assert.False(f.Edits.CanCancel);                                     // there is nothing to stop half way
        Assert.True(f.Edits.UndoRunning());                                  // taken, and nothing else happens
        await f.PumpAsync(() => edit.IsCompleted);

        Assert.Null(f.Edits.ActivityText);
        Assert.Equal(["older", "older"], f.Query("SELECT t.name FROM file_tags ft JOIN tags t ON t.id = ft.tag_id"));
        Assert.True(f.Undo.CanUndo);
    }

    [AvaloniaFact]
    public async Task The_step_of_an_edit_asked_before_does_not_count_as_newer()
    {
        await using var f = await TagFixture.OpenAsync(2);
        var first = f.Edits.AddAsync(f.Files, [Tag("first")]);
        using var hold = new ManualResetEventSlim();
        var second = f.Edits.AddAsync(f.Files, [.. Enumerable.Range(0, 3_000).Select(i => Tag("second" + i))]);
        f.Edits.Progressed = _ => hold.Wait(TestContext.Current.CancellationToken);
        await f.PumpAsync(() => first.IsCompleted, "the first edit");

        Assert.True(f.Edits.UndoRunning());
        hold.Set();
        await f.PumpAsync(() => second.IsCompleted);

        Assert.Equal(["first"], f.Query("SELECT DISTINCT t.name FROM file_tags ft JOIN tags t ON t.id = ft.tag_id"));
    }

    [AvaloniaFact]
    public async Task Ctrl_z_during_an_edit_too_large_to_undo_promises_nothing_and_undoes_nothing_older()
    {
        await using var f = await TagFixture.OpenAsync(3, undoBytes: 2_000);
        await f.Edits.AddAsync([f.Files[0]], [Tag("older")]);
        await f.SettleAsync();
        Assert.True(f.Undo.CanUndo);
        f.Dialogs.ConfirmAnswer = true;

        var edit = f.Edits.AddAsync(f.Files, [.. Enumerable.Range(0, 30).Select(i => Tag("many" + i))]);
        Assert.True(f.Edits.UndoRunning());
        Assert.Null(f.Edits.ActivityText);
        await f.PumpAsync(() => edit.IsCompleted);

        Assert.Equal(["91"], f.Query("SELECT count(*) FROM file_tags"));
    }

    [AvaloniaFact]
    public async Task Ctrl_z_that_marks_a_waiting_edit_names_it_and_not_the_one_whose_progress_shows()
    {
        await using var f = await TagFixture.OpenAsync(6_000);
        using var hold = new ManualResetEventSlim();
        f.Edits.Progressed = _ => hold.Wait(TestContext.Current.CancellationToken);
        var large = f.Edits.AddAsync(f.Files, [Tag("sky")]);
        var rating = f.Edits.RateAsync([f.Files[0]], FileRating.Explicit);
        try
        {
            Assert.True(f.Edits.UndoRunning());

            Assert.Equal("Tagging 0 of 6,000 files. The rating change that waits will be undone", f.Edits.ActivityText);
        }
        finally
        {
            hold.Set();
        }

        await f.PumpAsync(() => large.IsCompleted && rating.IsCompleted, "the edits");
        Assert.Equal(["6000"], f.Query("SELECT count(*) FROM file_tags"));
    }

    [AvaloniaFact]
    public async Task An_edit_marked_for_undo_that_fails_part_way_says_both()
    {
        await using var f = await TagFixture.OpenAsync(6_000);
        f.Sql($"CREATE TRIGGER full BEFORE INSERT ON file_tags WHEN new.file_id > {f.Files[5_500]} BEGIN SELECT RAISE(ABORT, 'the disk is full'); END");

        var edit = f.Edits.AddAsync(f.Files, [Tag("sky")]);
        Assert.True(f.Edits.UndoRunning());
        await f.PumpAsync(() => edit.IsCompleted);

        var toast = Assert.Single(f.Toasts.Shown);
        Assert.StartsWith("The change failed part way: ", toast.Text);
        Assert.Contains("the disk is full", toast.Text);
        Assert.EndsWith("The part that was saved has been undone.", toast.Text);
        Assert.Empty(toast.Actions);
        Assert.Equal(["0"], f.Query("SELECT count(*) FROM file_tags"));
    }
}
