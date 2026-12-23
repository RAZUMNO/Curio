using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Undo;
using Curio.Data.Folders;

namespace Curio.App.Tests;

public class FolderTreeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task The_sidebar_has_the_folder_tree_and_no_disabled_placeholder()
    {
        await using var f = await FolderFixture.OpenAsync(0);
        Assert.Equal(["inbox", "all", "trash", "tags", "downloads"], f.Page.NavItems.Select(n => n.Key));
        Assert.Equal(Strings.FoldersNew, f.Named<Button>("NewFolderButton").Content);
        Assert.True(f.List.IsEffectivelyVisible);
        Assert.IsType<VirtualizingStackPanel>(f.List.ItemsPanelRoot);
    }

    [AvaloniaFact]
    public async Task Folders_open_and_close_with_the_arrow_and_the_arrow_keys_and_Enter_opens()
    {
        await using var f = await FolderFixture.OpenAsync(0);
        var a = await f.FolderAsync("A");
        var b = await f.FolderAsync("B", a);
        await f.FolderAsync("C", b);
        await f.FolderAsync("D");
        Assert.Equal(["A", "D"], f.RowNames());

        f.FocusRow("A");
        f.Press(Key.Right, PhysicalKey.ArrowRight);
        Assert.Equal(["A", "  B", "D"], f.RowNames());
        f.Press(Key.Right, PhysicalKey.ArrowRight);
        Assert.Equal("B", f.Tree.Cursor!.Name);
        f.Press(Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal("D", f.Tree.Cursor!.Name);
        f.Press(Key.Up, PhysicalKey.ArrowUp);
        f.Press(Key.Left, PhysicalKey.ArrowLeft);   // closed already: to the parent
        Assert.Equal("A", f.Tree.Cursor!.Name);
        f.Press(Key.Left, PhysicalKey.ArrowLeft);
        Assert.Equal(["A", "D"], f.RowNames());

        var arrow = f.Container("A").GetVisualDescendants().OfType<Button>().Single(x => x.Classes.Contains("arrow"));
        Assert.Equal(Strings.FoldersExpand, Avalonia.Automation.AutomationProperties.GetName(arrow));
        arrow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["A", "  B", "D"], f.RowNames());
        Assert.Null(f.Search.Folder);   // the arrow does not open the folder

        f.FocusRow("B");
        f.Press(Key.Enter, PhysicalKey.Enter);
        Assert.Equal(b, f.Search.Folder!.Folder);
        Assert.True(f.Row("B").IsCurrent);
    }

    [AvaloniaFact]
    public async Task Deleting_a_folder_that_is_being_deleted_does_nothing()
    {
        await using var f = await FolderFixture.OpenAsync(0);
        var art = await f.FolderAsync("Art");
        var first = f.Page.FolderChanges!.DeleteAsync(art);
        var second = f.Page.FolderChanges.DeleteAsync(art);
        await f.UntilAsync(() => first.IsCompleted && second.IsCompleted, "both presses");
        await f.SettledAsync();
        Assert.Equal("Deleted the folder Art.", Assert.Single(f.Toasts.Shown).Text);

        // Brought back by Undo, it can be deleted again.
        await f.Toasts.Shown[0].Actions.Single().Run();
        await f.UntilAsync(() => f.Host.Folders.Tree.Count == 1, "it back");
        await f.Page.FolderChanges.DeleteAsync(f.Host.Folders.Tree.Children(null).Single().Id);
        await f.UntilAsync(() => f.Host.Folders.Tree.Count == 0, "it gone");
    }

    [AvaloniaFact]
    public async Task A_click_opens_a_folder()
    {
        await using var f = await FolderFixture.OpenAsync(0);
        var a = await f.FolderAsync("Art");
        var item = f.Container("Art");
        var at = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), f.Window)!.Value;
        f.Window.MouseDown(at, MouseButton.Left);
        f.Window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(a, f.Search.Folder!.Folder);
    }

    [AvaloniaFact]
    public async Task Ten_thousand_folders_are_one_virtualized_list()
    {
        await using var f = await FolderFixture.OpenAsync(0);
        await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 10000)
                INSERT INTO folders(kind, parent_id, name, name_key, position, created_at)
                SELECT 'manual', NULL, 'Folder ' || i, 'folder ' || i, i, 0 FROM n
                """;
            return cmd.ExecuteNonQuery();
        });
        f.Host.Folders.Committed(tree: true, smart: false, []);
        await f.UntilAsync(() => f.Tree.Rows.Count == 10_000, "the rows");
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.InRange(f.List.GetRealizedContainers().Count(), 1, 100);
        var first = f.Tree.Rows[0];
        f.Tree.Refresh();
        Assert.Same(first, f.Tree.Rows[0]);
        f.Tree.Reveal(f.Tree.Rows[9_000].Id);
        Dispatcher.UIThread.RunJobs();
        f.Window.UpdateLayout();
        Assert.NotNull(f.List.ContainerFromItem(f.Tree.Rows[9_000]));
    }

    [AvaloniaFact]
    public async Task A_folder_made_by_others_appears_without_losing_selection_place_or_what_is_open()
    {
        await using var f = await FolderFixture.OpenAsync(0);
        var parents = new List<long>();
        for (var i = 0; i < 40; i++) parents.Add(await f.FolderAsync($"F{i:00}"));
        await f.FolderAsync("child", parents[30]);
        f.Tree.Reveal(parents[35]);
        f.Tree.Toggle(f.Row("F30"));
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var scroll = f.List.GetVisualDescendants().OfType<ScrollViewer>().First();
        var offset = scroll.Offset.Y;
        Assert.True(offset > 0);
        var row = f.Row("F35");
        var changes = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        f.Tree.Rows.CollectionChanged += (_, e) => changes.Add(e.Action);

        await f.FolderAsync("Imported", parents[5]);   // as an import would
        await f.FolderAsync("Last");
        await f.UntilAsync(() => f.Tree.Rows.Any(r => r.Name == "Last"));
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.Same(row, f.Tree.Cursor);
        Assert.Same(row, f.List.SelectedItem);
        Assert.True(f.Row("F30").IsOpen);
        Assert.Equal(offset, scroll.Offset.Y);
        Assert.True(f.Row("F05").HasChildren);
        Assert.All(changes, a => Assert.Equal(System.Collections.Specialized.NotifyCollectionChangedAction.Add, a));
    }

    [AvaloniaTheory]
    [InlineData("abcdef", "abcdef")]
    [InlineData("abcdef", "fabcde")]
    [InlineData("abcdef", "bcdefa")]
    [InlineData("abcdef", "")]
    [InlineData("", "abc")]
    [InlineData("abcdef", "axcyez")]
    [InlineData("abcdef", "fedcba")]
    public void The_row_list_changes_to_the_target(string from, string to)
    {
        var rows = "abcdefxyz".ToDictionary(c => c, c => new FolderRowViewModel(c) { Name = c.ToString() });
        var list = new FolderRowList();
        list.Apply([.. from.Select(c => rows[c])]);
        var mirror = list.ToList();
        list.CollectionChanged += (_, e) =>
        {
            if (e.OldItems is not null) mirror.RemoveRange(e.OldStartingIndex, e.OldItems.Count);
            if (e.NewItems is not null) mirror.InsertRange(e.NewStartingIndex, e.NewItems.Cast<FolderRowViewModel>());
        };
        list.Apply([.. to.Select(c => rows[c])]);
        Assert.Equal(to, string.Concat(list.Select(r => r.Name)));
        Assert.Equal(to, string.Concat(mirror.Select(r => r.Name)));
    }

    // ---- new, rename, delete

    private static Func<FolderNameViewModel, Task> Type(string name, Action<FolderNameViewModel>? after = null) => async vm =>
    {
        vm.Text = name;
        await vm.ConfirmAsync(byEnter: true);
        after?.Invoke(vm);
    };

    private static ToastMessage Toast(FolderFixture f, string text) => Assert.Single(f.Toasts.Shown, t => t.Text == text);

    [AvaloniaFact]
    public async Task New_and_new_subfolder_ask_a_name_and_can_be_undone()
    {
        await using var f = await FolderFixture.OpenAsync(0);
        f.Dialogs.OnFolderName = Type("Art");
        f.Named<Button>("NewFolderButton").Command!.Execute(null);
        await f.SettledAsync();
        Assert.Equal(["Art"], f.RowNames());
        Assert.Equal(Strings.FoldersNewTitle, f.Dialogs.FolderNames[0].Title);
        Assert.Equal("Art", f.Tree.Cursor!.Name);

        f.Dialogs.OnFolderName = Type("Sketches");
        f.Tree.NewSubfolderCommand.Execute(null);
        await f.SettledAsync();
        Assert.Equal(["Art", "  Sketches"], f.RowNames());
        var toast = Toast(f, "Created the folder Sketches.");
        Assert.Equal(Strings.ToastUndo, Assert.Single(toast.Actions).Label);

        await f.Page.Undo.UndoAsync(Ct);
        await f.UntilAsync(() => f.Tree.Rows.Count == 1);
        await f.Page.Undo.UndoAsync(Ct);
        await f.UntilAsync(() => f.Tree.Rows.Count == 0);
    }

    [AvaloniaFact]
    public async Task A_refused_name_is_said_in_the_dialog()
    {
        await using var f = await FolderFixture.OpenAsync(0);
        await f.FolderAsync("Art");
        var errors = new List<string?>();
        f.Dialogs.OnFolderName = async vm =>
        {
            foreach (var name in new[] { "art", "a/b", "  " })
            {
                vm.Text = name;
                await vm.ConfirmAsync(byEnter: false);
                errors.Add(vm.Error);
                Assert.False(vm.IsClosed);
            }
        };
        f.Tree.NewCommand.Execute(null);
        await f.SettledAsync();
        Assert.Equal([Strings.FoldersNameTaken, Strings.FoldersNameInvalid, Strings.FoldersNameInvalid], errors);
        Assert.Single(f.Tree.Rows);
        Assert.Empty(f.Toasts.Shown);
    }

    [AvaloniaFact]
    public async Task F2_renames_the_open_folders_scope_shows_the_new_name_and_Ctrl_Z_takes_it_back()
    {
        await using var f = await FolderFixture.OpenAsync(2);
        var a = await f.FolderAsync("Art");
        await f.PutAsync(a, f.Files[0]);
        await f.OpenFolderAsync("Art", 1);
        f.Dialogs.OnFolderName = Type("Pictures");
        f.FocusRow("Art");
        f.Press(Key.F2, PhysicalKey.F2);
        await f.SettledAsync();
        Assert.Equal(Strings.FoldersRenameTitle, f.Dialogs.FolderNames[0].Title);
        Assert.Equal(["Pictures"], f.RowNames());
        await f.UntilAsync(() => f.Named<Button>("ScopeButton").Content as string == "in Pictures");
        Toast(f, "Renamed the folder to Pictures.");

        f.Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        await f.UntilAsync(() => f.Named<Button>("ScopeButton").Content as string == "in Art");
    }

    [AvaloniaFact]
    public async Task Del_and_F2_act_only_while_the_tree_has_the_focus()
    {
        await using var f = await FolderFixture.OpenAsync(2);
        await f.FolderAsync("Art");
        f.Tree.Cursor = f.Row("Art");
        f.Named<TextBox>("SearchText").Focus();
        f.Press(Key.Delete, PhysicalKey.Delete);
        f.Press(Key.F2, PhysicalKey.F2);
        await f.SettledAsync();
        Assert.Empty(f.Dialogs.FolderNames);
        Assert.Empty(f.Dialogs.Confirms);
        Assert.Single(f.Tree.Rows);

        f.FocusRow("Art");
        f.Press(Key.Delete, PhysicalKey.Delete);
        await f.SettledAsync();
        Assert.Empty(f.Tree.Rows);
    }

    [AvaloniaFact]
    public async Task An_empty_folder_is_deleted_at_once_and_one_with_content_is_asked_about()
    {
        await using var f = await FolderFixture.OpenAsync(3);
        var a = await f.FolderAsync("Art");
        var b = await f.FolderAsync("Sub", a);
        await f.PutAsync(b, f.Files[0], f.Files[1]);
        await f.FolderAsync("Empty");

        f.Tree.Cursor = f.Row("Empty");
        f.Tree.DeleteCommand.Execute(null);
        await f.SettledAsync();
        Assert.Empty(f.Dialogs.Confirms);
        Toast(f, "Deleted the folder Empty.");

        f.Dialogs.ConfirmAnswer = false;
        f.Tree.Cursor = f.Row("Art");
        f.Tree.DeleteCommand.Execute(null);
        await f.SettledAsync();
        var asked = Assert.Single(f.Dialogs.Confirms);
        Assert.Equal("Delete the folder Art? Its subfolder is deleted too. 2 files are in it or below it. "
            + "No file is deleted; files stay in your library. You can undo this.", asked.Message);
        Assert.Contains(f.Tree.Rows, r => r.Name == "Art");

        f.Dialogs.ConfirmAnswer = true;
        f.Tree.DeleteCommand.Execute(null);
        await f.SettledAsync();
        await f.UntilAsync(() => f.Tree.Rows.Count == 0);
        Assert.Equal(3, f.Query("SELECT count(*) FROM files"));
        var toast = Toast(f, "Deleted the folder Art.");
        await Assert.Single(toast.Actions).Run();
        await f.UntilAsync(() => f.Tree.Rows.Count == 1);
        Assert.Equal(2, f.Query("SELECT count(*) FROM folder_files"));
    }

    [AvaloniaFact]
    public async Task A_deletion_too_large_to_undo_says_so_and_offers_no_undo()
    {
        await using var f = await FolderFixture.OpenAsync(2);
        var a = await f.FolderAsync("Art");
        await f.PutAsync(a, f.Files);
        var undo = new UndoHistory(maxBytes: 100);
        var edits = new FolderEdits(f.Host, f.Page.Ui, undo);
        var deleting = edits.DeleteAsync(a);
        await f.UntilAsync(() => deleting.IsCompleted);
        Assert.EndsWith("No file is deleted; files stay in your library. " + Strings.TagsCannotUndo, Assert.Single(f.Dialogs.Confirms).Message);
        Assert.False(undo.CanUndo);
        Assert.Empty(Assert.Single(f.Toasts.Shown).Actions);
    }

    [AvaloniaFact]
    public async Task Deleting_the_open_folder_goes_back_to_the_library()
    {
        await using var f = await FolderFixture.OpenAsync(3);
        var a = await f.FolderAsync("Art");
        await f.PutAsync(a, f.Files[0]);
        await f.OpenFolderAsync("Art", 1);
        await f.Host.Folders.DeleteAsync(a, Ct);
        await f.UntilAsync(() => f.Search.Folder is null);
        Assert.Equal("all", f.Page.SelectedView!.Key);
        await f.ShowsAsync(3);
    }

    [AvaloniaFact]
    public async Task A_change_of_the_open_folders_subfolders_reads_the_grid_again()
    {
        await using var f = await FolderFixture.OpenAsync(3);
        var a = await f.FolderAsync("Art");
        var other = await f.FolderAsync("Other");
        await f.PutAsync(a, f.Files[0]);
        await f.PutAsync(other, f.Files[1]);
        await f.OpenFolderAsync("Art", 1);
        await f.Host.Folders.MoveAsync(other, a, 0, Ct);
        await f.ShowsAsync(2);
    }

    // ---- drag

    [AvaloniaFact]
    public async Task A_dropped_folder_moves_into_between_or_to_the_top()
    {
        await using var f = await FolderFixture.OpenAsync(0);
        var a = await f.FolderAsync("A");
        var b = await f.FolderAsync("B");
        var c = await f.FolderAsync("C");

        await f.Tree.DropAsync(c, a, FolderDropZone.Into);
        await f.SettledAsync();
        Assert.Equal(a, f.Host.Folders.Tree.Get(c)!.Parent);
        Toast(f, "Moved the folder C.");

        await f.Tree.DropAsync(b, a, FolderDropZone.Before);
        await f.SettledAsync();
        Assert.Equal([b, a], f.Host.Folders.Tree.Children(null).Select(n => n.Id));

        await f.Tree.DropAsync(b, a, FolderDropZone.After);
        await f.SettledAsync();
        Assert.Equal([a, b], f.Host.Folders.Tree.Children(null).Select(n => n.Id));

        await f.Tree.DropAsync(c, null, FolderDropZone.Top);
        await f.SettledAsync();
        Assert.Equal([a, b, c], f.Host.Folders.Tree.Children(null).Select(n => n.Id));

        await f.Page.Undo.UndoAsync(Ct);
        await f.UntilAsync(() => f.Host.Folders.Tree.Get(c)!.Parent == a);
    }

    [AvaloniaFact]
    public async Task A_place_inside_itself_is_not_allowed()
    {
        await using var f = await FolderFixture.OpenAsync(0);
        var a = await f.FolderAsync("A");
        var b = await f.FolderAsync("B", a);
        var c = await f.FolderAsync("C", b);
        foreach (var zone in new[] { FolderDropZone.Into, FolderDropZone.Before, FolderDropZone.After })
        {
            Assert.False(f.Tree.CanDrop(a, a, zone));
            Assert.False(f.Tree.CanDrop(a, c, zone));
        }

        Assert.False(f.Tree.CanDrop(b, c, FolderDropZone.Into));
        Assert.True(f.Tree.CanDrop(c, a, FolderDropZone.Into));
        await f.Tree.DropAsync(a, c, FolderDropZone.Into);
        await f.SettledAsync();
        Assert.Null(f.Host.Folders.Tree.Get(a)!.Parent);
        Assert.Empty(f.Toasts.Shown);
    }

    private static Point At(FolderFixture f, Control control, double part) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height * part), f.Window)!.Value;

    private static DragDropEffects Drag(FolderFixture f, Point at, IDataTransfer data, params RawDragEventType[] kinds)
    {
        foreach (var kind in kinds) f.Window.DragDrop(at, kind, data, DragDropEffects.Move);
        Dispatcher.UIThread.RunJobs();
        return DragDropEffects.Move;
    }

    [AvaloniaFact]
    public async Task Dragging_in_the_tree_marks_the_place_and_drops_there()
    {
        await using var f = await FolderFixture.OpenAsync(0);
        var a = await f.FolderAsync("A");
        var b = await f.FolderAsync("B");
        var c = await f.FolderAsync("C");
        var data = FolderTree.Data(c);

        Drag(f, At(f, f.Container("B"), 0.1), data, RawDragEventType.DragEnter, RawDragEventType.DragOver);
        Assert.Equal(FolderDropZone.Before, f.Row("B").Drop);
        Drag(f, At(f, f.Container("A"), 0.5), data, RawDragEventType.DragOver);
        Assert.Equal(FolderDropZone.Into, f.Row("A").Drop);
        Assert.Null(f.Row("B").Drop);
        Drag(f, At(f, f.Container("C"), 0.5), data, RawDragEventType.DragOver);   // itself
        Assert.All(f.Tree.Rows, r => Assert.Null(r.Drop));

        Drag(f, At(f, f.Container("A"), 0.5), data, RawDragEventType.DragOver, RawDragEventType.Drop);
        await f.SettledAsync();
        Assert.Equal(a, f.Host.Folders.Tree.Get(c)!.Parent);

        Drag(f, At(f, f.Named<Border>("FolderHeading"), 0.5), FolderTree.Data(c), RawDragEventType.DragEnter,
            RawDragEventType.DragOver, RawDragEventType.Drop);
        await f.SettledAsync();
        Assert.Null(f.Host.Folders.Tree.Get(c)!.Parent);
        Assert.Equal([a, b, c], f.Host.Folders.Tree.Children(null).Select(n => n.Id));
    }

    [AvaloniaFact]
    public async Task Pressing_and_moving_on_a_row_starts_a_drag_of_that_folder()
    {
        await using var f = await FolderFixture.OpenAsync(0);
        var a = await f.FolderAsync("A");
        var view = f.Window.GetVisualDescendants().OfType<FolderTree>().Single();
        IDataTransfer? dragged = null;
        view.StartDrag = (_, data) =>
        {
            dragged = data;
            return Task.CompletedTask;
        };
        var at = At(f, f.Container("A"), 0.5);
        f.Window.MouseDown(at, MouseButton.Left);
        f.Window.MouseMove(at + new Point(30, 0), RawInputModifiers.LeftMouseButton);
        f.Window.MouseUp(at + new Point(30, 0), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(a, dragged!.TryGetValue(FolderTree.Format)!.Folder);
    }

    // ---- undo wording

    private sealed class Step(string kind, UndoResult result) : IUndoStep
    {
        public string Kind => kind;
        public int Files => 0;
        public long Bytes => 1;
        public Task<UndoResult> UndoAsync(IProgress<int>? progress, CancellationToken ct) => Task.FromResult(result);
    }

    public static TheoryData<string, UndoResult, string> Wordings => new()
    {
        { UndoKinds.FolderCreated, new UndoResult(0, 0, Kept: true), Strings.UndoFolderKept },
        { UndoKinds.SmartSaved, new UndoResult(0, 0, Kept: true), Strings.UndoSmartKept },
        { UndoKinds.FolderRenamed, new UndoResult(0, 0, NameTaken: true), Strings.UndoNameTakenFolder },
        { UndoKinds.FolderDeleted, new UndoResult(0, 0, NameTaken: true), Strings.UndoNameTakenFolder },
        { UndoKinds.FolderMoved, new UndoResult(0, 1), Strings.UndoGoneFolder },
        { UndoKinds.FolderDeleted, new UndoResult(0, 1), Strings.UndoGoneFileOne },
        { UndoKinds.FolderDeleted, new UndoResult(0, 2), "2 files no longer exist." },
        { UndoKinds.FolderFilesAdded, new UndoResult(0, 1), Strings.UndoGoneFolderItemOne },
        { UndoKinds.FolderFilesRemoved, new UndoResult(0, 3), "3 files or folders no longer exist." },
        { UndoKinds.FolderOrder, new UndoResult(0, 1), Strings.UndoGoneFolderItemOne },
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
    public async Task The_folders_menu_acts_on_the_row_that_was_right_clicked()
    {
        await using var f = await FolderFixture.OpenAsync(0);
        await f.FolderAsync("A");
        await f.FolderAsync("B");
        f.Tree.Cursor = f.Row("A");
        var at = At(f, f.Container("B"), 0.5);
        f.Window.MouseDown(at, MouseButton.Right);
        f.Window.MouseUp(at, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("B", f.Tree.Cursor!.Name);
        Assert.Null(f.Search.Folder);   // a right click does not open

        var menu = f.List.ContextMenu!;
        Assert.True(menu.IsOpen);
        var items = menu.Items.OfType<MenuItem>().ToList();
        Assert.Equal([Strings.FoldersNewSub, Strings.FoldersRename, Strings.GridExport, Strings.FoldersIncludeSubfolders, Strings.FoldersDelete],
            items.Select(i => i.Header as string));
        Assert.True(items[3].IsChecked);
        items[3].IsChecked = false;
        Assert.False(f.Tree.IncludeSubfolders);
        items[4].Command!.Execute(null);
        await f.SettledAsync();
        await f.UntilAsync(() => f.Tree.Rows.Count == 1);
        Assert.Equal(["A"], f.RowNames());
    }

    // ---- closing

    [AvaloniaFact]
    public async Task Closing_the_library_from_the_shell_closes_the_folder_dialog_and_leaves_the_tree_alone()
    {
        using var files = new HostFixture();
        var dialogs = new FakeDialogService();
        var options = new HostOptions { Ffmpeg = files.NoFfmpeg(), MaintenanceDelay = (_, ct) => Task.Delay(Timeout.InfiniteTimeSpan, ct) };
        var shell = new ShellViewModel(AvaloniaUiDispatcher.Instance, dialogs,
            new AppSettingsStore(Path.Combine(files.Tmp.Path, "settings.json")), files.Platform())
        {
            OpenForTests = (request, progress, ct) => LibraryHost.OpenAsync(request, files.Platform(), progress, ct, options),
        };
        await shell.OpenLibraryAsync(new HostOpenRequest(files.Root, Create: true));
        var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
        var shown = new TaskCompletionSource<FolderNameViewModel>();
        dialogs.OnFolderName = vm =>
        {
            var closed = new TaskCompletionSource();
            vm.Closed += _ => closed.TrySetResult();
            shown.TrySetResult(vm);
            return closed.Task;
        };
        page.Folders!.NewCommand.Execute(null);
        var dialog = await shown.Task;
        var closing = shell.CloseLibraryAsync();
        var start = Environment.TickCount64;
        while (!closing.IsCompleted || !page.FolderChanges!.Running.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            Assert.True(Environment.TickCount64 - start < 30_000, "closing hangs");
            await Task.Delay(5, Ct);
        }

        await closing;
        Assert.True(dialog.IsClosed);
    }

    [AvaloniaFact]
    public async Task After_closing_nothing_of_the_tree_touches_the_screen()
    {
        await using var f = await FolderFixture.OpenAsync(0);
        await f.FolderAsync("A");
        var closed = 0;
        f.Dialogs.OnFolderName = vm =>
        {
            var wait = new TaskCompletionSource();
            vm.Closed += _ =>
            {
                closed++;
                wait.TrySetResult();
            };
            return wait.Task;
        };
        f.Tree.NewCommand.Execute(null);
        await f.UntilAsync(() => f.Dialogs.FolderNames.Count == 1);
        await f.CloseAsync();
        Assert.Equal(1, closed);

        await f.Host.Folders.CreateAsync(null, "Later", Ct);
        Dispatcher.UIThread.RunJobs();
        await Task.Delay(50, Ct);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["A"], f.RowNames());
        f.Tree.NewCommand.Execute(null);
        Assert.Single(f.Dialogs.FolderNames);
    }
}
