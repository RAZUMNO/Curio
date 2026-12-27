using System.Globalization;
using Avalonia.Headless.XUnit;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Tags;
using Curio.Data.Tags;
using Curio.Data.Tests;
using Xunit;
using static Curio.App.Tests.TagsPageFixture;

namespace Curio.App.Tests;

public class TagActionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Format(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    private static TagRequest Request(string name, string group = "", string? display = null) =>
        new(new TagRef(group, name), display ?? name);

    private static async Task<TagsPageFixture> SeededAsync(int files = 4)
    {
        var f = await OpenAsync();
        await SearchTestSupport.SeedAsync(f.Host, files);
        return f;
    }

    private static async Task<long> GiveAsync(TagsPageFixture f, string name, string group, params long[] files)
    {
        await f.Host.Tags.AddAsync(files, [Request(name, group)], null, Ct);
        return (await f.Host.Suggest.FindAsync(group, name, Ct))!.Id;
    }

    private static async Task<string[]> TagsAsync(TagsPageFixture f)
    {
        var ids = await TagPageQueries.IdsAsync(f.Host.Session.Db, "", null, TagSort.Name, false, Ct);
        var rows = await TagPageQueries.RowsAsync(f.Host.Session.Db, ids, Ct);
        return [.. rows.Select(r => $"{r.Info.Ref} {r.Info.Display} {r.Info.FileCount}{(r.SynonymOf is null ? "" : " = " + r.SynonymOf)}{(r.Parents == 0 ? "" : " p" + r.Parents)}")];
    }

    // What the dialog shows once its reads are in.
    private static async Task TypeAsync(TagNameDialogViewModel vm, string text)
    {
        vm.Text = text;
        await SettleAsync(vm);
    }

    private static async Task SettleAsync(TagNameDialogViewModel vm)
    {
        await UntilAsync(() => vm.Idle.IsCompleted, "the dialog's reads");
        await vm.Idle;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    private static async Task ActAsync(TagsPageFixture f, Task action)
    {
        await UntilAsync(() => action.IsCompleted, "the action");
        await action;
        await f.SettledAsync();
    }

    private static async Task UndoFromToastAsync(TagsPageFixture f, string text)
    {
        var toast = f.Toasts.Shown[^1];
        Assert.Equal(text, toast.Text);
        var undo = Assert.Single(toast.Actions);
        Assert.Equal(Strings.ToastUndo, undo.Label);
        await ActAsync(f, undo.Run());
    }

    [AvaloniaFact]
    public async Task A_rename_starts_with_the_name_suggests_and_keeps_no_synonym_unless_ticked()
    {
        await using var f = await SeededAsync();
        var saber = await GiveAsync(f, "saber_alter", "character", 1, 2);
        await GiveAsync(f, "saber_lily", "character", 3);
        f.Dialogs.TagNameDialog = async vm =>
        {
            await SettleAsync(vm);
            Assert.Equal("character:saber_alter", vm.Text);
            Assert.False(vm.KeepSynonym);
            Assert.True(vm.CanKeepSynonym);
            Assert.Equal((Strings.TagsDialogRenameTitle, Strings.TagsDialogRename), (vm.Title, vm.ConfirmText));
            Assert.Empty(vm.Suggestions);

            await TypeAsync(vm, "character:saber");
            Assert.Equal(["saber_lily"], vm.Suggestions.Select(s => s.Text));   // not the tag itself
            await TypeAsync(vm, "character:Saber Black");
            Assert.False(vm.IsMerge);
            await vm.ConfirmAsync(byEnter: true);
            Assert.True(vm.IsClosed);
        };

        await ActAsync(f, f.Tags.Actions.RenameAsync(saber));

        Assert.Equal(["character:saber_black Saber Black 2", "character:saber_lily saber_lily 1"], await TagsAsync(f));
        await UndoFromToastAsync(f, Format(Strings.TagsDoneRenamed, "character:saber_alter", "character:Saber Black"));
        Assert.Equal(["character:saber_alter saber_alter 2", "character:saber_lily saber_lily 1"], await TagsAsync(f));
    }

    [AvaloniaFact]
    public async Task A_rename_with_the_tick_keeps_the_old_name_and_ctrl_z_takes_it_back()
    {
        await using var f = await SeededAsync();
        var tag = await GiveAsync(f, "sky", "", 1);
        f.Dialogs.TagNameDialog = async vm =>
        {
            vm.KeepSynonym = true;
            await TypeAsync(vm, "blue sky");
            await vm.ConfirmAsync(byEnter: false);
        };

        await ActAsync(f, f.Tags.Actions.RenameAsync(tag));
        Assert.Equal(["blue_sky blue sky 1", "sky sky 0 = blue sky"], await TagsAsync(f));

        f.Page.UndoCommand!.Execute(null);
        await UntilAsync(() => !f.Page.Undo.CanUndo, "the undo");
        await Task.Delay(50, Ct);
        await f.SettledAsync();
        Assert.Equal(["sky sky 1"], await TagsAsync(f));
    }

    [AvaloniaFact]
    public async Task A_taken_name_says_so_and_the_button_merges_but_enter_does_not()
    {
        await using var f = await SeededAsync();
        var sabre = await GiveAsync(f, "sabre", "", 1, 2);
        var saber = await GiveAsync(f, "saber", "", 3);
        await f.Host.Tags.AddSynonymAsync(await f.TagAsync("sabel"), sabre, Ct);
        f.Dialogs.TagNameDialog = async vm =>
        {
            await TypeAsync(vm, "saber");
            Assert.True(vm.IsMerge);
            Assert.Equal(Strings.TagsDialogMerge, vm.ConfirmText);
            Assert.Equal(
                string.Join('\n',
                    "saber already exists on 1 file.",
                    "“sabre” is on 2 files and has 1 rule.",
                    "Merging moves its files and rules to “saber” and deletes “sabre”.",
                    "You can undo this."),
                vm.Notice);

            await vm.ConfirmAsync(byEnter: true);
            Assert.False(vm.IsClosed);
            Assert.Equal(Strings.TagsDialogMergeByButton, vm.Error);
            Assert.Equal(3, (await TagsAsync(f)).Length);

            vm.KeepSynonym = true;
            Assert.Contains("and keeps it as a synonym.", vm.Notice, StringComparison.Ordinal);
            vm.KeepSynonym = false;
            await vm.ConfirmAsync(byEnter: false);
            Assert.True(vm.IsClosed, vm.Error);
        };

        await ActAsync(f, f.Tags.Actions.RenameAsync(sabre));

        Assert.Equal(["sabel sabel 0 = saber", "saber saber 3"], await TagsAsync(f));
        await UndoFromToastAsync(f, Format(Strings.TagsDoneMerged, "sabre", "saber"));
        Assert.Equal(["sabel sabel 0 = sabre", "saber saber 1", "sabre sabre 2"], await TagsAsync(f));
    }

    [AvaloniaFact]
    public async Task A_confirm_before_the_name_was_looked_up_merges_only_after_the_button_said_so()
    {
        await using var f = await SeededAsync();
        var a = await GiveAsync(f, "aaa", "", 1);
        await GiveAsync(f, "bbb", "", 2);
        f.Dialogs.TagNameDialog = async vm =>
        {
            vm.Text = "bbb";                           // the button still says Rename
            await vm.ConfirmAsync(byEnter: false);
            Assert.False(vm.IsClosed);
            Assert.True(vm.IsMerge);
            Assert.Equal(Format(Strings.TagsDialogChanged, Strings.TagsDialogMerge), vm.Error);
            Assert.Equal(2, (await TagsAsync(f)).Length);
            vm.Cancel();
        };

        await ActAsync(f, f.Tags.Actions.RenameAsync(a));
        Assert.Single(f.Dialogs.TagNameDialogs);
        Assert.Empty(f.Toasts.Shown);
        Assert.False(f.Page.Undo.CanUndo);
    }

    [AvaloniaFact]
    public async Task A_merge_too_large_to_undo_asks_first()
    {
        await using var f = await SeededAsync();
        var a = await GiveAsync(f, "aaa", "", 1);
        await GiveAsync(f, "bbb", "", 2);
        f.Tags.Actions.Fits = _ => false;
        f.Dialogs.ConfirmAnswer = false;
        f.Dialogs.TagNameDialog = async vm =>
        {
            await TypeAsync(vm, "bbb");
            Assert.EndsWith(Strings.TagsCannotUndo, vm.Notice, StringComparison.Ordinal);
            await vm.ConfirmAsync(byEnter: false);
            Assert.False(vm.IsClosed);
            Assert.Null(vm.Error);
            Assert.Equal(2, (await TagsAsync(f)).Length);
            f.Dialogs.ConfirmAnswer = true;
            await vm.ConfirmAsync(byEnter: false);
        };

        await ActAsync(f, f.Tags.Actions.RenameAsync(a));

        Assert.Equal((Strings.TagsUndoTooLargeTitle, Strings.TagsUndoTooLargeMessage, Strings.TagsUndoTooLargeContinue), f.Dialogs.Confirms[^1]);
        Assert.Equal((true, true), (f.Dialogs.LastCancelByDefault, f.Dialogs.LastDanger));
        Assert.Equal(["bbb bbb 2"], await TagsAsync(f));
    }

    [AvaloniaFact]
    public async Task A_synonym_is_a_new_or_existing_tag_that_then_means_this_one()
    {
        await using var f = await SeededAsync();
        var grand = await GiveAsync(f, "fate_grand_order", "series", 1);
        await GiveAsync(f, "fgo", "", 2, 3);
        f.Dialogs.TagNameDialog = async vm =>
        {
            Assert.Equal((Strings.TagsDialogSynonymTitle, Strings.TagsDialogAdd, ""), (vm.Title, vm.ConfirmText, vm.Text));
            Assert.False(vm.CanKeepSynonym);
            await TypeAsync(vm, "fgo");
            Assert.Equal("“fgo” is on 2 files. They will show what “series:fate_grand_order” shows.", vm.Notice);
            await vm.ConfirmAsync(byEnter: true);
        };

        await ActAsync(f, f.Tags.Actions.AddSynonymAsync(grand));

        Assert.Equal(["series:fate_grand_order fate_grand_order 1", "fgo fgo 2 = series:fate_grand_order"], await TagsAsync(f));
        await UndoFromToastAsync(f, Format(Strings.TagsDoneSynonym, "fgo", "series:fate_grand_order"));
        Assert.Equal(["series:fate_grand_order fate_grand_order 1", "fgo fgo 2"], await TagsAsync(f));
    }

    [AvaloniaFact]
    public async Task A_parent_takes_the_group_that_alone_has_the_name_and_asks_when_several_do()
    {
        await using var f = await SeededAsync();
        var saber = await GiveAsync(f, "saber", "character", 1);
        await GiveAsync(f, "fate", "series", 2);
        await GiveAsync(f, "twin", "series", 2);
        await GiveAsync(f, "twin", "artist", 2);
        f.Dialogs.TagNameDialog = async vm =>
        {
            Assert.Equal(Strings.TagsDialogParentTitle, vm.Title);
            await TypeAsync(vm, "twin");
            await vm.ConfirmAsync(byEnter: true);
            if (vm.SelectedIndex >= 0) await vm.ConfirmAsync(byEnter: true);
            Assert.False(vm.IsClosed);
            Assert.Equal(Format(Strings.TagsDialogSeveral, "twin"), vm.Error);

            await TypeAsync(vm, "fate");
            Assert.Equal("“series:fate” is on 1 file.", vm.Notice);
            await vm.ConfirmAsync(byEnter: true);
        };

        await ActAsync(f, f.Tags.Actions.AddParentAsync(saber));

        Assert.Contains("character:saber saber 1 p1", await TagsAsync(f));
        await UndoFromToastAsync(f, Format(Strings.TagsDoneParent, "character:saber", "series:fate"));
        Assert.Contains("character:saber saber 1", await TagsAsync(f));
    }

    [AvaloniaFact]
    public async Task A_loop_is_refused_in_the_dialog_with_the_loop_named()
    {
        await using var f = await SeededAsync();
        var saber = await GiveAsync(f, "saber", "", 1);
        var fate = await GiveAsync(f, "fate", "", 2);
        await f.Host.Tags.AddParentAsync(saber, fate, Ct);
        f.Dialogs.TagNameDialog = async vm =>
        {
            await TypeAsync(vm, "saber");
            await vm.ConfirmAsync(byEnter: false);
            Assert.False(vm.IsClosed);
            Assert.Equal("This would make a loop: fate → saber → fate.", vm.Error);

            await TypeAsync(vm, "fate");
            await vm.ConfirmAsync(byEnter: false);
            Assert.Equal(Strings.TagsDialogSelfParent, vm.Error);
            vm.Cancel();
        };

        await ActAsync(f, f.Tags.Actions.AddParentAsync(fate));

        Assert.Single(f.Dialogs.TagNameDialogs);
        Assert.Empty(f.Toasts.Shown);
        Assert.Contains("fate fate 1", await TagsAsync(f));
    }

    [AvaloniaFact]
    public async Task A_merge_that_would_make_a_loop_is_refused_with_the_loop_named()
    {
        await using var f = await SeededAsync();
        var (a, b, c) = (await GiveAsync(f, "aaa", "", 1), await GiveAsync(f, "bbb", "", 2), await GiveAsync(f, "ccc", "", 3));
        await f.Host.Tags.AddParentAsync(a, b, Ct);
        await f.Host.Tags.AddParentAsync(b, c, Ct);
        var before = await TagsAsync(f);
        f.Dialogs.TagNameDialog = async vm =>
        {
            await TypeAsync(vm, "aaa");
            await vm.ConfirmAsync(byEnter: false);
            Assert.False(vm.IsClosed);
            Assert.StartsWith("Merging would make a loop: ", vm.Error, StringComparison.Ordinal);
            Assert.Contains("aaa → ", vm.Error, StringComparison.Ordinal);
            Assert.Contains("bbb", vm.Error, StringComparison.Ordinal);
            vm.Cancel();
        };

        await ActAsync(f, f.Tags.Actions.RenameAsync(c));

        Assert.Single(f.Dialogs.TagNameDialogs);
        Assert.Equal(before, await TagsAsync(f));
    }

    [AvaloniaFact]
    public async Task A_synonym_that_has_a_target_is_refused_in_words()
    {
        await using var f = await SeededAsync();
        var (saber, rin) = (await GiveAsync(f, "saber", "", 1), await GiveAsync(f, "rin", "", 2));
        await f.Host.Tags.AddSynonymAsync(await f.TagAsync("sabre"), rin, Ct);
        f.Dialogs.TagNameDialog = async vm =>
        {
            await TypeAsync(vm, "sabre");
            await vm.ConfirmAsync(byEnter: false);
            Assert.Equal(Format(Strings.TagsDialogHasSynonym, "sabre", "rin"), vm.Error);
            vm.Cancel();
        };

        await ActAsync(f, f.Tags.Actions.AddSynonymAsync(saber));
        Assert.Single(f.Dialogs.TagNameDialogs);
        Assert.Empty(f.Toasts.Shown);
    }

    [AvaloniaFact]
    public async Task A_tag_that_vanished_or_was_renamed_while_the_dialog_was_open_is_said()
    {
        await using var f = await SeededAsync();
        var a = await GiveAsync(f, "aaa", "", 1);
        f.Dialogs.TagNameDialog = async vm =>
        {
            await TypeAsync(vm, "zzz");
            await f.Host.Tags.RenameAsync(a, Request("other"), false, Ct);
            await vm.ConfirmAsync(byEnter: false);
            Assert.Equal(Strings.TagsDialogRenamedMeanwhile, vm.Error);

            await f.Host.Tags.DeleteAsync([a], Ct);
            await vm.ConfirmAsync(byEnter: false);
            Assert.Equal(Strings.TagsDialogGone, vm.Error);
            Assert.False(vm.IsClosed);
            vm.Cancel();
        };

        await ActAsync(f, f.Tags.Actions.RenameAsync(a));
        Assert.Empty(await TagsAsync(f));

        f.Dialogs.TagNameDialog = null;
        await ActAsync(f, f.Tags.Actions.AddParentAsync(a));
        Assert.Equal(Strings.TagsDialogGone, f.Toasts.Shown[^1].Text);
    }

    [AvaloniaFact]
    public async Task Delete_says_how_many_files_and_rules_and_enter_answers_no()
    {
        await using var f = await SeededAsync();
        var saber = await GiveAsync(f, "saber", "", 1, 2, 3);
        await f.Host.Tags.AddSynonymAsync(await f.TagAsync("sabre"), saber, Ct);
        await f.Host.Tags.AddParentAsync(saber, await f.TagAsync("fate"), Ct);
        await f.Host.Trash.TrashAsync(3);
        f.Dialogs.ConfirmAnswer = false;

        await ActAsync(f, f.Tags.Actions.DeleteAsync([saber]));

        Assert.Equal((Strings.TagsDeleteTitleOne,
            "Delete “saber”? It is on 3 files. 1 of them is in the Trash. 2 rules are deleted too. The files themselves stay. You can undo this.",
            Strings.TagsDeleteConfirm), f.Dialogs.Confirms[^1]);
        Assert.True(f.Dialogs.LastCancelByDefault);
        Assert.Equal(3, (await TagsAsync(f)).Length);
        Assert.Empty(f.Toasts.Shown);

        f.Dialogs.ConfirmAnswer = true;
        await ActAsync(f, f.Tags.Actions.DeleteAsync([saber]));
        Assert.Equal(["fate fate 0", "sabre sabre 0"], await TagsAsync(f));
        await UndoFromToastAsync(f, Format(Strings.TagsDoneDeletedOne, "saber"));
        Assert.Equal(["fate fate 0", "saber saber 2 p1", "sabre sabre 0 = saber"], await TagsAsync(f));
    }

    [AvaloniaFact]
    public async Task Delete_of_several_counts_each_file_once_and_is_one_step()
    {
        await using var f = await SeededAsync();
        var (a, b) = (await GiveAsync(f, "aaa", "", 1, 2), await GiveAsync(f, "bbb", "", 2));
        f.Tags.Actions.Fits = _ => false;

        await ActAsync(f, f.Tags.Actions.DeleteAsync([a, b]));

        Assert.Equal((Strings.TagsDeleteTitle,
            "Delete 2 tags? Together they are on 2 files. No rules go with them. The files themselves stay. This can’t be undone.",
            Strings.TagsDeleteConfirm), f.Dialogs.Confirms[^1]);
        Assert.Empty(await TagsAsync(f));
        Assert.Equal(Format(Strings.TagsDoneDeleted, 2), f.Toasts.Shown[^1].Text);
    }

    [AvaloniaFact]
    public async Task Delete_asks_again_when_the_tag_changed_and_says_when_it_is_gone()
    {
        await using var f = await SeededAsync();
        var a = await GiveAsync(f, "aaa", "", 1);
        var asked = 0;
        f.Dialogs.Confirm = async () =>
        {
            if (++asked == 1)
            {
                await f.Host.Tags.AddAsync([2], [Request("aaa")], null, Ct);
                return true;
            }

            await f.Host.Tags.DeleteAsync([a], Ct);
            return true;
        };

        await ActAsync(f, f.Tags.Actions.DeleteAsync([a]));

        Assert.Equal(2, f.Dialogs.Confirms.Count);
        Assert.Contains("It is on 1 file.", f.Dialogs.Confirms[0].Message, StringComparison.Ordinal);
        Assert.Contains("It is on 2 files.", f.Dialogs.Confirms[1].Message, StringComparison.Ordinal);
        Assert.StartsWith(Strings.TagsChangedMeanwhile + " ", f.Dialogs.Confirms[1].Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Strings.TagsChangedMeanwhile, f.Dialogs.Confirms[0].Message, StringComparison.Ordinal);
        Assert.Equal(Strings.TagsDeleteGone, f.Toasts.Shown[^1].Text);
    }

    [AvaloniaFact]
    public async Task Clear_unused_lists_them_ticked_and_deletes_the_ticked_in_one_step()
    {
        await using var f = await SeededAsync();
        await GiveAsync(f, "used", "", 1);
        await f.TagAsync("aaa");
        await f.TagAsync("bbb");
        await f.TagAsync("ccc", "artist");
        f.Dialogs.UnusedDialog = async vm =>
        {
            Assert.Equal(["aaa", "bbb", "artist:ccc"], vm.Items.Select(i => i.Name));
            Assert.All(vm.Items, i => Assert.True(i.IsTicked));
            Assert.Equal("3 tags are on no file and have no rule. The ticked ones are deleted. You can undo this.", vm.Intro);
            vm.Items[1].IsTicked = false;
            Assert.Equal(Format(Strings.TagsUnusedDelete, 2), vm.DeleteText);
            // One of them comes into use before Delete is pressed.
            await f.Host.Tags.AddAsync([2], [Request("ccc", "artist")], null, Ct);
            return true;
        };

        await ActAsync(f, f.Tags.Actions.ClearUnusedAsync());

        Assert.Equal(["bbb bbb 0", "artist:ccc ccc 1", "used used 1"], await TagsAsync(f));
        await UndoFromToastAsync(f, Strings.TagsDoneClearedOne + " " + Strings.TagsDoneKeptOne);
        Assert.Equal(["aaa aaa 0", "bbb bbb 0", "artist:ccc ccc 1", "used used 1"], await TagsAsync(f));
    }

    [AvaloniaFact]
    public async Task Clear_unused_with_nothing_ticked_or_nothing_unused_changes_nothing()
    {
        await using var f = await SeededAsync();
        await GiveAsync(f, "used", "", 1);

        await ActAsync(f, f.Tags.Actions.ClearUnusedAsync());
        Assert.Empty(f.Dialogs.UnusedDialogs);
        Assert.Equal(Strings.TagsNoneUnused, f.Toasts.Shown[^1].Text);

        await f.TagAsync("aaa");
        await ActAsync(f, f.Tags.Actions.ClearUnusedAsync());   // cancelled
        Assert.Equal(2, (await TagsAsync(f)).Length);
        Assert.False(f.Page.Undo.CanUndo);
    }

    [AvaloniaFact]
    public async Task The_selected_tags_rules_are_listed_and_removed_even_when_they_loop()
    {
        await using var f = await SeededAsync();
        var (a, b) = (await GiveAsync(f, "aaa", "", 1), await GiveAsync(f, "bbb", "", 2));
        TagSeed.Parent(f.Host.Session.Db, a, b);
        TagSeed.Parent(f.Host.Session.Db, b, a);
        await f.ShowAsync();
        await f.RowsAsync();
        Assert.Equal(Strings.TagsDetailNone, f.Tags.Detail.Title);

        f.Tags.Selection.Select(0);
        await UntilAsync(() => f.Tags.Detail.Rules.Count == 2, "the rules");
        Assert.Equal("aaa", f.Tags.Detail.Title);
        Assert.Equal(["Parent: bbb", "Child: bbb"], f.Tags.Detail.Rules.Select(r => r.Text));
        Assert.Equal("Remove the rule “Parent: bbb”", f.Tags.Detail.Rules[0].RemoveName);

        f.Tags.Detail.Rules[1].Remove.Execute(null);
        await ActAsync(f, f.Tags.Actions.Running);
        await UntilAsync(() => f.Tags.Detail.Rules.Count == 1, "the rule gone");
        Assert.False(f.Host.Tags.RulesBroken);
        await UndoFromToastAsync(f, Format(Strings.TagsDoneParentRemoved, "bbb", "aaa"));

        f.Tags.Selection.Select(1);
        await UntilAsync(() => f.Tags.Detail.HasSelection && !f.Tags.Detail.HasOne, "two");
        Assert.Equal(Format(Strings.TagsDetailMany, 2), f.Tags.Detail.Title);
    }

    [AvaloniaFact]
    public async Task Remove_leaves_a_synonym_rule_that_is_no_longer_what_its_line_says()
    {
        await using var f = await SeededAsync();
        var (a, b, c) = (await f.TagAsync("aaa"), await f.TagAsync("bbb"), await f.TagAsync("ccc"));
        await f.Host.Tags.AddSynonymAsync(a, b, Ct);
        var line = new TagRule(TagRuleKind.SynonymOf, a, b, new TagRef("", "bbb"), "bbb");
        await f.Host.Tags.RemoveSynonymAsync(a, Ct);
        await f.Host.Tags.AddSynonymAsync(a, c, Ct);

        await ActAsync(f, f.Tags.Actions.RemoveRuleAsync(line));

        Assert.Equal(["aaa aaa 0 = ccc", "bbb bbb 0", "ccc ccc 0"], await TagsAsync(f));
        Assert.Equal(Strings.TagsDoneRuleGone, f.Toasts.Shown[^1].Text);
        Assert.False(f.Page.Undo.CanUndo);
    }

    [AvaloniaFact]
    public async Task The_synonym_prompt_is_true_for_a_tag_that_is_a_synonym_itself()
    {
        await using var f = await SeededAsync();
        var (a, b) = (await f.TagAsync("aaa"), await f.TagAsync("bbb"));
        await f.Host.Tags.AddSynonymAsync(a, b, Ct);
        f.Dialogs.TagNameDialog = vm =>
        {
            Assert.Equal("Another name for “aaa”. A file given that name shows the same as a file given “aaa”.", vm.Prompt);
            vm.Cancel();
            return Task.CompletedTask;
        };

        await ActAsync(f, f.Tags.Actions.AddSynonymAsync(a));
        Assert.Single(f.Dialogs.TagNameDialogs);
        Assert.Empty(f.Toasts.Shown);   // an assertion that failed in the window would show as a failed action
    }

    [AvaloniaFact]
    public async Task The_tag_panels_menu_opens_the_same_dialogs()
    {
        await using var f = await SeededAsync();
        await GiveAsync(f, "aaa", "", 1);
        // The panel follows the grid's selection, also when the grid's files arrive late: select the file there.
        var grid = f.Page.Grid!;
        await grid.RefreshAsync();   // the page's first search ran before the files were there
        await UntilAsync(() => grid.Items.Count == 4, "the grid");
        grid.Selection.Select(Enumerable.Range(0, grid.Items.Count).First(i => grid.Items.IdAt(i) == 1));
        await UntilAsync(() => f.Page.Tags!.Groups.Count == 1, "the panel");
        f.Page.ShowSelection();   // what a late arrival does: it changes nothing now
        var item = f.Page.Tags!.Groups[0].Tags[0];

        foreach (var (command, title) in new[]
                 {
                     (item.Rename, Strings.TagsDialogRenameTitle), (item.AddSynonym, Strings.TagsDialogSynonymTitle),
                     (item.AddParent, Strings.TagsDialogParentTitle),
                 })
        {
            var count = f.Dialogs.TagNameDialogs.Count;
            command.Execute(null);
            await ActAsync(f, f.Tags.Actions.Running);
            Assert.Equal(count + 1, f.Dialogs.TagNameDialogs.Count);
            Assert.Equal(title, f.Dialogs.TagNameDialogs[^1].Title);
        }
    }

    [AvaloniaFact]
    public async Task Closing_the_library_closes_an_open_dialog_and_changes_nothing()
    {
        await using var f = await SeededAsync();
        var a = await GiveAsync(f, "aaa", "", 1);
        var open = new TaskCompletionSource();
        f.Dialogs.TagNameDialog = async vm =>
        {
            var closed = new TaskCompletionSource();
            vm.Closed += _ => closed.TrySetResult();
            open.SetResult();
            await closed.Task;
        };
        var action = f.Tags.Actions.RenameAsync(a);
        await UntilAsync(() => open.Task.IsCompleted, "the dialog");

        var closing = f.Tags.CloseAsync();

        await UntilAsync(() => closing.IsCompleted && action.IsCompleted, "closing");
        await closing;
        Assert.True(f.Dialogs.TagNameDialogs[0].IsClosed);
        await f.Tags.Actions.DeleteAsync([a]);
        Assert.Empty(f.Dialogs.Confirms);
        Assert.Equal(["aaa aaa 1"], await TagsAsync(f));
    }

    // Holds the database's writer, so that whoever asks for a change keeps the tag service's gate until released.
    private static (Task Held, ManualResetEventSlim Hold) HoldWriter(TagsPageFixture f)
    {
        var hold = new ManualResetEventSlim();   // not disposed: the writer may still be about to wait on it
        var held = f.Host.Session.Db.Writer.RunAsync((_, _) => hold.Wait(TimeSpan.FromSeconds(30)) ? 1 : 0, Ct);
        return (held, hold);
    }

    [AvaloniaFact]
    public async Task Cancel_works_while_the_rename_waits_for_another_change()
    {
        await using var f = await SeededAsync();
        var tag = await GiveAsync(f, "aaa", "", 1);
        var (held, hold) = HoldWriter(f);
        var other = f.TagAsync("other");
        await Task.Delay(100, Ct);
        f.Dialogs.TagNameDialog = async vm =>
        {
            await TypeAsync(vm, "renamed");
            var confirm = vm.ConfirmAsync(byEnter: false);
            await UntilAsync(() => vm.IsBusy, "the change");
            await Task.Delay(100, Ct);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            vm.Cancel();

            Assert.True(vm.IsClosed);
            await UntilAsync(() => confirm.IsCompleted, "the cancelled change");
        };

        try
        {
            var action = f.Tags.Actions.RenameAsync(tag);
            await UntilAsync(() => action.IsCompleted, "the action");
            await action;
        }
        finally
        {
            hold.Set();
        }

        await held;
        await other;
        await f.SettledAsync();
        Assert.Equal(["aaa aaa 1", "other other 0"], await TagsAsync(f));
        Assert.Empty(f.Toasts.Shown);
    }

    [AvaloniaFact]
    public async Task Cancel_is_no_longer_offered_once_the_waiting_change_has_begun()
    {
        await using var f = await SeededAsync();
        var tag = await GiveAsync(f, "aaa", "", 1);
        var (held, hold) = HoldWriter(f);
        var other = f.TagAsync("other");
        await Task.Delay(100, Ct);
        var (heldAgain, holdAgain) = (Task.CompletedTask, new ManualResetEventSlim());
        (bool Offered, bool Began, bool Busy, bool Cancel, bool Closed) seen = default;
        f.Dialogs.TagNameDialog = async vm =>
        {
            await TypeAsync(vm, "renamed");
            var confirm = vm.ConfirmAsync(byEnter: false);
            await UntilAsync(() => vm.IsWaiting, "the wait");
            seen.Offered = vm.CanCancel;

            // Queued behind the other change's write and ahead of this one's: this one then holds the tags, unfinished.
            heldAgain = f.Host.Session.Db.Writer.RunAsync((_, _) => holdAgain.Wait(TimeSpan.FromSeconds(30)) ? 1 : 0, Ct);
            hold.Set();
            // The change is held for 30 s at most; this gives up long before.
            for (var i = 0; i < 500 && vm.IsWaiting; i++)
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                await Task.Delay(10, Ct);
            }

            (seen.Began, seen.Busy, seen.Cancel) = (!vm.IsWaiting, vm.IsBusy, vm.CanCancel);
            vm.Cancel();
            seen.Closed = vm.IsClosed;
            holdAgain.Set();
            await confirm;
        };

        try
        {
            var action = f.Tags.Actions.RenameAsync(tag);
            await UntilAsync(() => action.IsCompleted, "the action");
            await action;
        }
        finally
        {
            hold.Set();
            holdAgain.Set();
        }

        await held;
        await heldAgain;
        await other;
        await f.SettledAsync();
        Assert.Equal((true, true, true, false, false), seen);
        Assert.Equal(["other other 0", "renamed renamed 1"], await TagsAsync(f));
    }

    [AvaloniaFact]
    public async Task Ctrl_z_while_a_delete_runs_leaves_the_step_before_it_and_says_so()
    {
        await using var f = await SeededAsync();
        var older = await f.TagAsync("older");
        var doomed = await f.TagAsync("doomed");
        f.Dialogs.ConfirmAnswer = true;
        await ActAsync(f, f.Tags.Actions.DeleteAsync([older]));
        var (held, hold) = HoldWriter(f);
        try
        {
            var delete = f.Tags.Actions.DeleteAsync([doomed]);
            await UntilAsync(() => f.Dialogs.Confirms.Count == 2, "the question");
            await Task.Delay(100, Ct);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            f.Page.UndoCommand!.Execute(null);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.Equal("A change is still being made. Press Ctrl+Z again when it has finished.", f.Page.ActivityText);
            Assert.True(f.Page.Undo.CanUndo);
            hold.Set();
            await ActAsync(f, delete);
        }
        finally
        {
            hold.Set();
        }

        await held;
        Assert.Equal("", f.Page.ActivityText);
        Assert.Empty(await TagsAsync(f));
    }
}
