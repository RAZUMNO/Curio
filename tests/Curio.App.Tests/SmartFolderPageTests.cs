using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Core.Undo;
using Curio.Data.Folders;
using Curio.Data.Tags;
using SortKey = Curio.Core.Search.SortKey;

namespace Curio.App.Tests;

/// <summary>Smart folders: saved searches in the sidebar and the buttons of the search box.</summary>
public class SmartFolderPageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SmartFoldersViewModel Smart(FolderFixture f) => f.Page.SmartFolders!;

    private static bool Shows(FolderFixture f, string button)
    {
        Dispatcher.UIThread.RunJobs();
        return f.Named<Button>(button).IsEffectivelyVisible;
    }

    private static string[] Names(FolderFixture f) => [.. Smart(f).Rows.Select(r => r.Name)];

    private static SmartRowViewModel Row(FolderFixture f, string name) => Smart(f).Rows.Single(r => r.Name == name);

    private static void Click(FolderFixture f, string button)
    {
        f.Named<Button>(button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        f.Named<Button>(button).Command?.Execute(null);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Name(FolderFixture f, string name) => f.Dialogs.OnFolderName = async vm =>
    {
        vm.Text = name;
        await vm.ConfirmAsync(byEnter: false);
    };

    private static async Task<long> SaveAsync(FolderFixture f, string name, string text, LibraryView view = LibraryView.All,
        SortOrder? sort = null)
    {
        var change = await f.Host.Folders.SaveSmartAsync(name, new SmartSearch(text, view, sort ?? SortOrder.Default), Ct);
        Assert.Null(change.Refusal);
        await f.UntilAsync(() => Smart(f).Rows.Any(r => r.Name == name), "the saved search in the sidebar");
        return change.Folder!.Value;
    }

    private static async Task OpenAsync(FolderFixture f, string name)
    {
        Smart(f).Open(Row(f, name));
        await f.UntilAsync(() => Row(f, name).IsCurrent, "the entry is marked");
    }

    private static SmartFolder Stored(FolderFixture f, string name) => f.Host.Folders.Smart.Single(s => s.Name == name);

    [AvaloniaFact]
    public async Task The_placeholder_is_gone_and_saving_is_offered_with_text_or_a_folder()
    {
        await using var f = await FolderFixture.OpenAsync();
        Assert.Equal(["inbox", "all", "trash", "tags", "downloads"], f.Page.NavItems.Select(n => n.Key));
        Assert.False(Shows(f, "SaveSearchButton"));
        f.Search.Text = "width:>1";
        Assert.True(Shows(f, "SaveSearchButton"));
        f.Search.Text = "  ";
        Assert.False(Shows(f, "SaveSearchButton"));
        await f.FolderAsync("Fate");
        await f.OpenFolderAsync("Fate", 0);
        Assert.True(Shows(f, "SaveSearchButton"));
        Assert.False(Shows(f, "UpdateSearchButton"));
        Assert.False(Shows(f, "SaveAsNewButton"));
    }

    [AvaloniaFact]
    public async Task Saving_asks_for_a_name_and_adds_the_search_to_the_sidebar()
    {
        await using var f = await FolderFixture.OpenAsync();
        f.Search.Text = "width:>1";
        f.Search.SortIndex = (int)SortKey.Size;
        Name(f, "Wide");
        Click(f, "SaveSearchButton");
        await f.SettledAsync();
        await f.UntilAsync(() => Smart(f).Rows.Count == 1);
        var dialog = Assert.Single(f.Dialogs.FolderNames);
        Assert.Equal(Strings.SmartFolderSaveTitle, dialog.Title);
        Assert.Equal("Saves the search: width:>1", dialog.Notice);
        var stored = Stored(f, "Wide");
        Assert.Equal(new SmartSearch("width:>1", LibraryView.Inbox, new SortOrder(SortKey.Size, true)), stored.Search);
        Assert.True(Row(f, "Wide").IsCurrent);
        Assert.False(Shows(f, "SaveSearchButton"));
        Assert.Equal("Saved the search Wide.", Assert.Single(f.Toasts.Shown).Text);
    }

    [AvaloniaFact]
    public async Task A_taken_name_offers_Update_and_Enter_does_not_press_it()
    {
        await using var f = await FolderFixture.OpenAsync();
        await SaveAsync(f, "Wide", "width:>1");
        f.Search.Text = "width:>2";
        string? error = null, button = null;
        var afterEnter = "";
        f.Dialogs.OnFolderName = async vm =>
        {
            vm.Text = "wide";
            await vm.ConfirmAsync(byEnter: true);
            (error, button) = (vm.Error, vm.ConfirmText);
            await vm.ConfirmAsync(byEnter: true);
            afterEnter = Stored(f, "Wide").Search.Text;
            await vm.ConfirmAsync(byEnter: false);
        };
        Click(f, "SaveSearchButton");
        await f.SettledAsync();
        Assert.Equal("There is already a smart folder named Wide. Press Update to give it this search.", error);
        Assert.Equal(Strings.SmartFolderUpdate, button);
        Assert.Equal("width:>1", afterEnter);
        await f.UntilAsync(() => Row(f, "Wide").IsCurrent);
        Assert.Equal("width:>2", Stored(f, "Wide").Search.Text);
        Assert.Equal(["Wide"], Names(f));
    }

    [AvaloniaFact]
    public async Task Another_name_after_the_offer_saves_a_new_one()
    {
        await using var f = await FolderFixture.OpenAsync();
        await SaveAsync(f, "Wide", "width:>1");
        f.Search.Text = "width:>2";
        var button = "";
        f.Dialogs.OnFolderName = async vm =>
        {
            vm.Text = "Wide";
            await vm.ConfirmAsync(byEnter: false);
            vm.Text = "Wider";
            button = vm.ConfirmText;
            await vm.ConfirmAsync(byEnter: true);
        };
        Click(f, "SaveSearchButton");
        await f.SettledAsync();
        await f.UntilAsync(() => Smart(f).Rows.Count == 2);
        Assert.Equal(Strings.SmartFolderSave, button);
        Assert.Equal("width:>1", Stored(f, "Wide").Search.Text);
        Assert.Equal("width:>2", Stored(f, "Wider").Search.Text);
    }

    [AvaloniaFact]
    public async Task Opening_one_puts_back_text_view_and_sort_and_searches_once()
    {
        await using var f = await FolderFixture.OpenAsync();
        await SaveAsync(f, "Wide", "width:>1", LibraryView.All, new SortOrder(SortKey.Size, false));
        await f.FolderAsync("Fate");
        await f.OpenFolderAsync("Fate", 0);
        var requests = new List<SearchRequest>();
        f.Search.SearchRequested += requests.Add;

        await OpenAsync(f, "Wide");

        var request = Assert.Single(requests);
        Assert.Equal("width:>1", f.Search.Text);
        Assert.Null(request.Folder);
        Assert.Null(f.Search.Folder);
        Assert.Equal(LibraryView.All, request.View);
        Assert.Equal(new SortOrder(SortKey.Size, false), request.Sort);
        Assert.Equal("all", f.Page.SelectedView!.Key);
        Assert.False(f.Row("Fate").IsCurrent);
        await f.ShowsAsync(6);
        Assert.True(Row(f, "Wide").IsCurrent);
        Assert.False(Shows(f, "SaveSearchButton"));
        Assert.False(Shows(f, "UpdateSearchButton"));
    }

    [AvaloniaTheory]
    [InlineData("text")]
    [InlineData("view")]
    [InlineData("sort")]
    public async Task After_a_change_Update_and_Save_as_new_are_offered(string change)
    {
        await using var f = await FolderFixture.OpenAsync();
        await SaveAsync(f, "Wide", "width:>1");
        await OpenAsync(f, "Wide");

        if (change == "text") f.Search.Text = "width:>2";
        else if (change == "view") f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "inbox");
        else f.Search.SortIndex = (int)SortKey.Size;

        Assert.True(Shows(f, "UpdateSearchButton"));
        Assert.True(Shows(f, "SaveAsNewButton"));
        Assert.False(Shows(f, "SaveSearchButton"));
        Assert.False(Row(f, "Wide").IsCurrent);
        Assert.Null(f.Named<ListBox>("SmartList").SelectedItem);   // the highlight goes with the mark

        Click(f, "UpdateSearchButton");
        await f.SettledAsync();
        await f.UntilAsync(() => Row(f, "Wide").IsCurrent);
        var stored = Stored(f, "Wide");
        Assert.Equal(change == "text" ? "width:>2" : "width:>1", stored.Search.Text);
        Assert.Equal(change == "view" ? LibraryView.Inbox : LibraryView.All, stored.Search.View);
        Assert.Equal(change == "sort" ? SortKey.Size : SortKey.Imported, stored.Search.Sort.Key);
        Assert.False(Shows(f, "UpdateSearchButton"));
        Assert.Equal("Updated the smart folder Wide.", f.Toasts.Shown[^1].Text);
    }

    [AvaloniaFact]
    public async Task Save_as_new_keeps_the_open_one_and_marks_the_new_one()
    {
        await using var f = await FolderFixture.OpenAsync();
        await SaveAsync(f, "Wide", "width:>1");
        await OpenAsync(f, "Wide");
        f.Search.Text = "width:>2";
        Name(f, "Wider");
        Click(f, "SaveAsNewButton");
        await f.SettledAsync();
        await f.UntilAsync(() => Smart(f).Rows.Count == 2 && Row(f, "Wider").IsCurrent);
        Assert.Equal("width:>1", Stored(f, "Wide").Search.Text);
        Assert.False(Row(f, "Wide").IsCurrent);
    }

    [AvaloniaFact]
    public async Task Saving_inside_a_folder_puts_the_folder_in_front()
    {
        await using var f = await FolderFixture.OpenAsync();
        var art = await f.FolderAsync("My art");
        await f.FolderAsync("Fate", art);
        f.Tree.Reveal(f.Host.Folders.Tree.Children(art)[0].Id);
        await f.OpenFolderAsync("Fate", 0);
        f.Search.Text = "width:>1";
        Name(f, "Here");
        Click(f, "SaveSearchButton");
        await f.SettledAsync();
        await f.UntilAsync(() => Smart(f).Rows.Count == 1);
        const string whole = "folder:\"My art/Fate\" width:>1";
        Assert.Equal("Saves the search: " + whole, Assert.Single(f.Dialogs.FolderNames).Notice);
        Assert.Equal(whole, Stored(f, "Here").Search.Text);
        Assert.Equal(LibraryView.All, Stored(f, "Here").Search.View);
        // The folder stays open with the text as typed, so the entry is not marked.
        Assert.Equal("width:>1", f.Search.Text);
        Assert.False(Row(f, "Here").IsCurrent);
    }

    // Saved, "folder:X" takes the subfolders in, whatever the box says now.
    [AvaloniaTheory]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public async Task Saving_inside_a_folder_without_its_subfolders_says_they_come_along(bool included, bool hasSubfolders, bool said)
    {
        await using var f = await FolderFixture.OpenAsync();
        var art = await f.FolderAsync("Art");
        if (hasSubfolders) await f.FolderAsync("Fate", art);
        await f.OpenFolderAsync("Art", 0);
        f.Tree.IncludeSubfolders = included;
        f.Search.Text = "width:>1";
        Name(f, "Here");
        Click(f, "SaveSearchButton");
        await f.SettledAsync();

        var saves = "Saves the search: folder:Art width:>1";
        Assert.Equal(said ? saves + " " + Strings.SmartFolderSavesSubfolders : saves, Assert.Single(f.Dialogs.FolderNames).Notice);
    }

    [AvaloniaFact]
    public async Task The_Update_button_names_what_it_overwrites()
    {
        await using var f = await FolderFixture.OpenAsync();
        var name = "Wide pictures of " + new string('x', 60);
        await SaveAsync(f, name, "width:>1");
        Smart(f).Open(Row(f, name));
        f.Search.Text = "width:>2";

        Assert.True(Shows(f, "UpdateSearchButton"));
        var button = f.Named<Button>("UpdateSearchButton");
        var whole = "Update " + name;
        var text = Assert.Single(button.GetVisualDescendants().OfType<TextBlock>());
        Assert.Equal(whole, text.Text);
        Assert.Equal(TextTrimming.CharacterEllipsis, text.TextTrimming);
        Assert.True(text.Bounds.Width <= text.MaxWidth);
        Assert.False(double.IsPositiveInfinity(text.MaxWidth));
        Assert.Equal(whole, ToolTip.GetTip(button));
        Assert.Equal(whole, AutomationProperties.GetName(button));

        await f.Host.Folders.RenameSmartAsync(Row(f, name).Id, "Narrow", Ct);
        await f.UntilAsync(() => text.Text == "Update Narrow", "the new name");
    }

    [AvaloniaFact]
    public async Task Opening_a_folder_leaves_the_smart_folder()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.FolderAsync("Fate");
        await SaveAsync(f, "Wide", "width:>1");
        await OpenAsync(f, "Wide");
        await f.OpenFolderAsync("Fate", 0);
        Assert.False(Row(f, "Wide").IsCurrent);
        Assert.False(Shows(f, "UpdateSearchButton"));
        Assert.True(Shows(f, "SaveSearchButton"));
    }

    [AvaloniaFact]
    public async Task A_text_that_no_longer_parses_opens_with_the_error_and_can_be_corrected()
    {
        await using var f = await FolderFixture.OpenAsync();
        await SaveAsync(f, "Broken", "width:>abc cat");
        await OpenAsync(f, "Broken");
        Assert.Equal("width:>abc cat", f.Search.Text);
        Assert.Contains(f.Search.Chips, c => c.HasError);
        Assert.True(f.Search.HasHint);

        f.Search.SortIndex = (int)SortKey.Size;
        Assert.True(Shows(f, "UpdateSearchButton"));
        Assert.False(f.Named<Button>("UpdateSearchButton").IsEffectivelyEnabled);   // not until it is right
        f.Search.Text = "width:>1";
        Assert.True(f.Named<Button>("UpdateSearchButton").IsEffectivelyEnabled);
        Assert.Equal("width:>abc cat", Stored(f, "Broken").Search.Text);
        Click(f, "UpdateSearchButton");
        await f.SettledAsync();
        await f.UntilAsync(() => Row(f, "Broken").IsCurrent);
        Assert.Equal("width:>1", Stored(f, "Broken").Search.Text);
    }

    private static ListBoxItem Item(FolderFixture f, string name)
    {
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return Assert.IsType<ListBoxItem>(f.Named<ListBox>("SmartList").ContainerFromItem(Row(f, name)));
    }

    private static void FocusRow(FolderFixture f, string name)
    {
        var item = Item(f, name);
        Smart(f).Cursor = Row(f, name);
        item.Focus(NavigationMethod.Directional);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Enter_opens_F2_renames_and_Del_deletes_without_asking_and_with_Undo()
    {
        await using var f = await FolderFixture.OpenAsync();
        await SaveAsync(f, "Wide", "width:>1");
        await SaveAsync(f, "Tall", "height:>1");

        FocusRow(f, "Tall");
        f.Press(Key.Enter, PhysicalKey.Enter);
        await f.UntilAsync(() => Row(f, "Tall").IsCurrent);
        Assert.Equal("height:>1", f.Search.Text);

        string? refused = null;
        f.Dialogs.OnFolderName = async vm =>
        {
            Assert.Equal("Tall", vm.Text);
            vm.Text = "wide";
            await vm.ConfirmAsync(byEnter: true);
            refused = vm.Error;
            vm.Text = "High";
            await vm.ConfirmAsync(byEnter: true);
        };
        FocusRow(f, "Tall");
        f.Press(Key.F2, PhysicalKey.F2);
        await f.SettledAsync();
        await f.UntilAsync(() => Names(f).Contains("High"));
        Assert.Equal(Strings.SmartFolderNameTaken, refused);
        Assert.True(Row(f, "High").IsCurrent);   // the open one, under its new name

        FocusRow(f, "High");
        f.Press(Key.Delete, PhysicalKey.Delete);
        await f.SettledAsync();
        await f.UntilAsync(() => Smart(f).Rows.Count == 1);
        Assert.Empty(f.Dialogs.Confirms);
        var toast = f.Toasts.Shown[^1];
        Assert.Equal("Deleted the smart folder High.", toast.Text);
        Assert.True(Shows(f, "SaveSearchButton"));
        await toast.Actions.Single().Run();
        await f.UntilAsync(() => Smart(f).Rows.Count == 2);
        Assert.Equal(["Wide", "High"], Names(f));
    }

    [AvaloniaFact]
    public async Task Dragging_reorders_the_smart_folders()
    {
        await using var f = await FolderFixture.OpenAsync();
        await SaveAsync(f, "A", "a");
        await SaveAsync(f, "B", "b");
        await SaveAsync(f, "C", "c");
        var data = Views.SmartFolders.Data(Row(f, "C").Id);
        var target = Item(f, "A");
        var at = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height * 0.2), f.Window)!.Value;

        foreach (var kind in new[] { RawDragEventType.DragEnter, RawDragEventType.DragOver })
            f.Window.DragDrop(at, kind, data, DragDropEffects.Move);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Row(f, "A").DropBefore);
        f.Window.DragDrop(at, RawDragEventType.Drop, data, DragDropEffects.Move);
        await f.SettledAsync();

        await f.UntilAsync(() => Names(f) is ["C", "A", "B"]);
        Assert.All(Smart(f).Rows, r => Assert.False(r.DropBefore || r.DropAfter));
        Assert.Equal("Moved the smart folder C.", f.Toasts.Shown[^1].Text);

        await Smart(f).DropAsync(Row(f, "C").Id, Row(f, "A").Id, after: true);
        await f.UntilAsync(() => Names(f) is ["A", "C", "B"]);
    }

    [AvaloniaFact]
    public async Task Pressing_and_moving_on_a_row_starts_a_drag_of_it()
    {
        await using var f = await FolderFixture.OpenAsync(0);
        var id = await SaveAsync(f, "A", "a");
        var view = f.Window.GetVisualDescendants().OfType<Views.SmartFolders>().Single();
        IDataTransfer? dragged = null;
        view.StartDrag = (_, data) =>
        {
            dragged = data;
            return Task.CompletedTask;
        };
        var item = Item(f, "A");
        var at = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), f.Window)!.Value;
        f.Window.MouseDown(at, MouseButton.Left);
        f.Window.MouseMove(at + new Point(30, 0), RawInputModifiers.LeftMouseButton);
        f.Window.MouseUp(at + new Point(30, 0), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(id, dragged!.TryGetValue(Views.SmartFolders.Format)!.Id);
    }

    private static async Task<long> TagAsync(FolderFixture f, string name)
    {
        await f.Host.Tags.AddAsync(f.Files[..2], [new TagRequest(new TagRef("", name), name)], null, Ct);
        return f.Query($"SELECT id FROM tags WHERE name = '{name}'");
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_tag_rename_puts_the_new_text_in_the_box_only_when_it_was_not_changed(bool changed)
    {
        await using var f = await FolderFixture.OpenAsync();
        var tag = await TagAsync(f, "cat");
        await SaveAsync(f, "Cats", "cat");
        await OpenAsync(f, "Cats");
        await f.ShowsAsync(2);
        if (changed) f.Search.Text = "cat width:>1";

        f.Page.Grid!.Selection.Select(1);
        var told = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Host.Folders.Changed += change => { if (change.Smart) told.TrySetResult(); };   // after the page's own handler
        var rename = await f.Host.Tags.RenameAsync(tag, new TagRequest(new TagRef("", "neko"), "neko"), false, Ct);
        await told.Task;
        Dispatcher.UIThread.RunJobs();   // the page's posted refresh
        Assert.Equal("neko", Stored(f, "Cats").Search.Text);

        Assert.Equal(changed ? "cat width:>1" : "neko", f.Search.Text);
        Assert.Equal(!changed, Row(f, "Cats").IsCurrent);
        if (changed) return;
        await f.ShowsAsync(2);
        Assert.Equal([1], f.Page.Grid.Selection.SelectedIndexes);   // the same search: what was picked stays

        // Undoing the rename writes the old text back, and the box follows it again.
        await rename.Undo!.UndoAsync(null, Ct);
        await f.UntilAsync(() => f.Search.Text == "cat");
        Assert.True(Row(f, "Cats").IsCurrent);
    }

    [AvaloniaFact]
    public async Task Undoing_an_update_leaves_the_box_alone()
    {
        await using var f = await FolderFixture.OpenAsync();
        await SaveAsync(f, "Wide", "width:>1");
        await OpenAsync(f, "Wide");
        f.Search.Text = "width:>2";
        Assert.True(Shows(f, "UpdateSearchButton"));
        Click(f, "UpdateSearchButton");
        await f.SettledAsync();
        await f.UntilAsync(() => Row(f, "Wide").IsCurrent);

        await f.Toasts.Shown[^1].Actions.Single().Run();
        await f.UntilAsync(() => Stored(f, "Wide").Search.Text == "width:>1" && !Row(f, "Wide").IsCurrent);
        Assert.Equal("width:>2", f.Search.Text);
        Assert.True(Shows(f, "UpdateSearchButton"));
    }

    [AvaloniaFact]
    public async Task Deleting_a_smart_folder_that_is_being_deleted_does_nothing()
    {
        await using var f = await FolderFixture.OpenAsync();
        var id = await SaveAsync(f, "Wide", "width:>1");
        var first = f.Page.FolderChanges!.DeleteSmartAsync(id);
        var second = f.Page.FolderChanges.DeleteSmartAsync(id);
        await f.UntilAsync(() => first.IsCompleted && second.IsCompleted, "both presses");
        await f.SettledAsync();
        Assert.Equal("Deleted the smart folder Wide.", Assert.Single(f.Toasts.Shown).Text);
    }

    [AvaloniaFact]
    public async Task Once_an_update_was_undone_a_later_rename_to_the_replaced_text_is_shown()
    {
        await using var f = await FolderFixture.OpenAsync();
        var tag = await TagAsync(f, "cat");
        await SaveAsync(f, "Cats", "cat");
        await OpenAsync(f, "Cats");
        f.Search.Text = "dog";
        Click(f, "UpdateSearchButton");
        await f.SettledAsync();
        await f.UntilAsync(() => Row(f, "Cats").IsCurrent);
        await f.Toasts.Shown[^1].Actions.Single().Run();
        await f.UntilAsync(() => Stored(f, "Cats").Search.Text == "cat" && !Row(f, "Cats").IsCurrent);
        await f.SettledAsync();
        await OpenAsync(f, "Cats");

        await f.Host.Tags.RenameAsync(tag, new TagRequest(new TagRef("", "neko"), "neko"), false, Ct);
        await f.UntilAsync(() => f.Search.Text == "neko", "the first rename");
        await f.Host.Tags.RenameAsync(tag, new TagRequest(new TagRef("", "cat"), "cat"), false, Ct);
        await f.UntilAsync(() => Stored(f, "Cats").Search.Text == "cat", "the second rename");
        await f.UntilAsync(() => f.Search.Text == "cat", "the box to follow");
        Assert.True(Row(f, "Cats").IsCurrent);
    }

    private sealed class Step(string kind, UndoResult result) : IUndoStep
    {
        public string Kind => kind;
        public int Files => 0;
        public long Bytes => 1;
        public Task<UndoResult> UndoAsync(IProgress<int>? progress, CancellationToken ct) => Task.FromResult(result);
    }

    public static TheoryData<string, UndoResult, string> Wordings => new()
    {
        { UndoKinds.SmartSaved, new UndoResult(0, 1), Strings.UndoGoneSmart },
        { UndoKinds.SmartUpdated, new UndoResult(0, 1), Strings.UndoGoneSmart },
        { UndoKinds.SmartMoved, new UndoResult(0, 1), Strings.UndoGoneSmart },
        { UndoKinds.SmartRenamed, new UndoResult(0, 0, NameTaken: true), Strings.UndoNameTakenSmart },
        { UndoKinds.SmartDeleted, new UndoResult(0, 0, NameTaken: true), Strings.UndoNameTakenSmart },
    };

    [AvaloniaTheory]
    [MemberData(nameof(Wordings))]
    public async Task Undo_says_what_could_not_be_put_back(string kind, UndoResult result, string said)
    {
        var history = new UndoHistory();
        var toasts = new FakeToastService();
        var step = new Step(kind, result);
        history.Push(step);
        await UndoReport.RunAsync(history, step, toasts);
        Assert.Equal(said, Assert.Single(toasts.Shown).Text);
    }

    [AvaloniaFact]
    public async Task After_closing_nothing_of_the_smart_folders_touches_the_screen()
    {
        await using var f = await FolderFixture.OpenAsync();
        await SaveAsync(f, "Wide", "width:>1");
        f.Search.Text = "width:>2";
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Dialogs.OnFolderName = async vm =>
        {
            vm.Closed += _ => release.TrySetResult();
            asked.TrySetResult();
            await release.Task;
        };
        Click(f, "SaveSearchButton");
        await asked.Task;
        await f.CloseAsync();
        var dialog = Assert.Single(f.Dialogs.FolderNames);
        Assert.True(dialog.IsClosed);

        await f.Host.Folders.SaveSmartAsync("Later", new SmartSearch("x", LibraryView.All, SortOrder.Default), Ct);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["Wide"], Names(f));
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task Smart_folders_snapshot(string variant)
    {
        await using var f = await FolderFixture.OpenAsync(12, variant);
        var art = await f.FolderAsync("Art");
        await f.FolderAsync("Fate", art);
        await f.FolderAsync("Photos");
        await SaveAsync(f, "Wide pictures", "width:>1");
        await SaveAsync(f, "This week", "imported:7d");
        await SaveAsync(f, "A very long name of a saved search that cannot fit", "cat");
        await OpenAsync(f, "Wide pictures");
        await f.ShowsAsync(12);
        f.Search.Text = "width:>1 height:>1";
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var frame = Snapshots.Capture(f.Window, variant == "dark" ? "smart-folders" : "smart-folders-light");
        Assert.True(Snapshots.DistinctColors(frame) >= 4);
    }
}
