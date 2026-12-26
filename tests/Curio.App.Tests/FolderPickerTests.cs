using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.App.Views;

namespace Curio.App.Tests;

/// <summary>Files into folders and out of them by the keys: F opens the picker, Shift+Del takes out of the open folder.</summary>
public class FolderPickerTests
{
    private static ResultsGrid Grid(FolderFixture f) => f.Window.GetVisualDescendants().OfType<ResultsGrid>().Single();

    private static ListBox Tiles(FolderFixture f) => Grid(f).GetVisualDescendants().OfType<ListBox>().Single();

    // Selects the tiles at these places and puts the keys on the first of them.
    private static long[] Select(FolderFixture f, params int[] at)
    {
        var grid = f.Page.Grid!;
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Tiles(f).ContainerFromIndex(at[0])!.Focus(NavigationMethod.Tab);
        grid.Selection.Clear();
        foreach (var i in at) grid.Selection.Select(i);
        Dispatcher.UIThread.RunJobs();
        return [.. at.Order().Select(grid.Items.IdAt)];
    }

    private static long[] In(FolderFixture f, long folder) => [.. f.Files.Where(file =>
        f.Query($"SELECT count(*) FROM folder_files WHERE folder_id = {folder} AND file_id = {file}") == 1)];

    private static string[] Labels(FolderPickerViewModel vm) => [.. vm.Rows.Select(r => r.Label)];

    private static string Create(string path) => string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.FoldersPickerCreate, path);

    private static void ShiftDel(FolderFixture f) => f.Press(Key.Delete, PhysicalKey.Delete, RawInputModifiers.Shift);

    private static async Task<FolderPickerViewModel> PickAsync(FolderFixture f, string typed)
    {
        f.Dialogs.OnFolderPicker = vm =>
        {
            vm.Text = typed;
            vm.Choose();
            return Task.CompletedTask;
        };
        f.Press(Key.F, PhysicalKey.F);
        await f.SettledAsync();
        return f.Dialogs.FolderPickers[^1];
    }

    [AvaloniaFact]
    public async Task F_opens_the_picker_with_the_paths_the_last_used_first()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.ShowsAsync(6);
        var art = await f.FolderAsync("Art");
        await f.FolderAsync("Sketches", art);
        var photos = await f.FolderAsync("Photos");
        Select(f, 0);
        f.Press(Key.F, PhysicalKey.F);
        await f.SettledAsync();
        Assert.Equal(["Art", "Art/Sketches", "Photos"], Labels(Assert.Single(f.Dialogs.FolderPickers)));

        await PickAsync(f, "Photos");
        Assert.Equal(0, f.Dialogs.FolderPickers[^1].SelectedIndex);
        Select(f, 0);
        f.Dialogs.OnFolderPicker = null;
        f.Press(Key.F, PhysicalKey.F);
        await f.SettledAsync();
        Assert.Equal(["Photos", "Art", "Art/Sketches"], Labels(f.Dialogs.FolderPickers[^1]));
        Assert.Single(In(f, photos));   // cancelled: nothing more was added
    }

    [AvaloniaFact]
    public async Task The_list_is_filtered_by_any_part_of_the_path_and_offers_to_create_what_is_not_there()
    {
        await using var f = await FolderFixture.OpenAsync();
        var fate = await f.FolderAsync("Fate");
        await f.FolderAsync("Saber", fate);
        await f.FolderAsync("Photos");
        var vm = new FolderPickerViewModel(() => f.Host.Folders.Tree, [], 1);
        vm.Text = "ab";
        Assert.Equal(["Fate/Saber", Create("ab")], Labels(vm));
        vm.Text = "e/sa";
        Assert.Equal(["Fate/Saber", Create("e/sa")], Labels(vm));
        vm.Text = "fate/SABER";   // that very folder: nothing to create
        Assert.Equal(["Fate/Saber"], Labels(vm));
        vm.Text = "Fate/Rin";
        Assert.Equal([Create("Fate/Rin")], Labels(vm));
        vm.Text = " Fate / Rin ";
        Assert.Equal([Create("Fate/Rin")], Labels(vm));
        vm.Text = "Fate//Rin";   // an empty folder name
        Assert.Empty(vm.Rows);
        vm.Text = "";
        Assert.Equal(["Fate", "Fate/Saber", "Photos"], Labels(vm));
    }

    [AvaloniaFact]
    public async Task The_folder_typed_exactly_comes_first_and_is_the_one_Enter_takes()
    {
        await using var f = await FolderFixture.OpenAsync(0);
        var art = await f.FolderAsync("Art");
        await f.FolderAsync("Fate", art);
        var fate = await f.FolderAsync("Fate");
        var saber = await f.FolderAsync("Saber", fate);

        var vm = new FolderPickerViewModel(() => f.Host.Folders.Tree, [], 1) { Text = "fate" };
        Assert.Equal(["Fate", "Art/Fate", "Fate/Saber"], Labels(vm));
        Assert.Equal(0, vm.SelectedIndex);
        Assert.Equal(fate, vm.Rows[0].Folder);

        var recent = new FolderPickerViewModel(() => f.Host.Folders.Tree, [saber], 1) { Text = "Fate" };
        Assert.Equal(["Fate", "Fate/Saber", "Art/Fate"], Labels(recent));
        recent.Choose();
        Assert.Equal(fate, recent.Chosen!.Folder);
    }

    [AvaloniaFact]
    public async Task An_Enter_held_since_before_the_picker_opened_does_not_add()
    {
        await using var f = await FolderFixture.OpenAsync(0);
        await f.FolderAsync("Fate");
        var vm = new FolderPickerViewModel(() => f.Host.Folders.Tree, [], 1);
        var dialog = new FolderPickerDialog { DataContext = vm };
        dialog.Show();
        var now = 1_000L;
        dialog.Enter.Now = () => now;
        dialog.Enter.Opened();
        Dispatcher.UIThread.RunJobs();

        for (var i = 0; i < 3; i++)   // the key repeating
        {
            now += 100;
            dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.False(vm.IsClosed);
        dialog.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.IsClosed);
        Assert.Equal("Fate", vm.Chosen!.Label);
    }

    [AvaloniaFact]
    public async Task F_held_down_opens_one_picker()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.ShowsAsync(6);
        await f.FolderAsync("Fate");
        Select(f, 0);
        var open = new TaskCompletionSource();
        f.Dialogs.OnFolderPicker = _ => open.Task;
        f.Press(Key.F, PhysicalKey.F);
        f.Press(Key.F, PhysicalKey.F);
        f.Press(Key.F, PhysicalKey.F);
        open.SetResult();
        await f.SettledAsync();
        Assert.Single(f.Dialogs.FolderPickers);

        f.Press(Key.F, PhysicalKey.F);   // the next press is a new one
        await f.SettledAsync();
        Assert.Equal(2, f.Dialogs.FolderPickers.Count);
    }

    [AvaloniaFact]
    public async Task Enter_adds_the_selection_with_a_toast_that_can_undo()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.ShowsAsync(6);
        var fate = await f.FolderAsync("Fate");
        var ids = Select(f, 1, 3);
        await PickAsync(f, "fat");
        Assert.Equal(ids.Order(), In(f, fate));
        var toast = f.Toasts.Shown[^1];
        Assert.Equal("Added 2 files to Fate.", toast.Text);
        await toast.Actions.Single().Run();
        await f.SettledAsync();
        Assert.Empty(In(f, fate));

        Select(f, 0);
        await PickAsync(f, "Fate");
        Assert.Equal("Added to Fate.", f.Toasts.Shown[^1].Text);
        Select(f, 0);
        await PickAsync(f, "Fate");
        Assert.Equal("Already in Fate.", f.Toasts.Shown[^1].Text);
    }

    [AvaloniaFact]
    public async Task Create_makes_the_missing_folders_adds_the_files_and_undo_takes_both_back()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.ShowsAsync(6);
        var ids = Select(f, 0, 1);
        await PickAsync(f, "Fate/Saber");
        var tree = f.Host.Folders.Tree;
        var saber = tree.Find(["Fate", "Saber"])!.Id;
        Assert.Equal(ids.Order(), In(f, saber));
        Assert.Equal("Added 2 files to Fate/Saber.", f.Toasts.Shown[^1].Text);

        f.Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        await f.UntilAsync(() => f.Host.Folders.Tree.Count == 0, "the folders to go");
        Assert.Equal(0, f.Query("SELECT count(*) FROM folder_files"));
    }

    [AvaloniaFact]
    public async Task The_files_are_those_selected_when_F_was_pressed()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.ShowsAsync(6);
        var fate = await f.FolderAsync("Fate");
        var ids = Select(f, 2);
        f.Dialogs.OnFolderPicker = vm =>
        {
            f.Page.Grid!.Selection.Clear();
            f.Page.Grid.Selection.Select(5);
            vm.Text = "Fate";
            vm.Choose();
            return Task.CompletedTask;
        };
        f.Press(Key.F, PhysicalKey.F);
        await f.SettledAsync();
        Assert.Equal(ids, In(f, fate));
    }

    [AvaloniaFact]
    public async Task The_menu_offers_it_but_not_in_the_Trash_and_F_types_in_the_search_box()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.ShowsAsync(6);
        await f.FolderAsync("Fate");
        Select(f, 0);
        var menu = Tiles(f).ContextMenu!;
        var add = menu.Items.OfType<MenuItem>().Single(i => i.Name == "AddToFolderMenuItem");
        var remove = menu.Items.OfType<MenuItem>().Single(i => i.Name == "RemoveFromFolderMenuItem");
        menu.Open(Tiles(f));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Strings.FoldersAddTo, add.Header);
        Assert.True(add.IsVisible);
        Assert.False(remove.IsVisible);   // no folder is open
        add.Command!.Execute(null);
        await f.SettledAsync();
        Assert.Single(f.Dialogs.FolderPickers);
        menu.Close();

        f.Named<TextBox>("SearchText").Focus();
        f.Press(Key.F, PhysicalKey.F);
        await f.SettledAsync();
        Assert.Single(f.Dialogs.FolderPickers);

        await f.Host.Trash.TrashAsync(f.Files[0]);
        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "trash");
        await f.ShowsAsync(1);
        Select(f, 0);
        menu.Open(Tiles(f));
        Dispatcher.UIThread.RunJobs();
        Assert.False(add.IsVisible);
        menu.Close();
        f.Press(Key.F, PhysicalKey.F);
        await f.SettledAsync();
        Assert.Single(f.Dialogs.FolderPickers);
    }

    [AvaloniaFact]
    public async Task Files_added_to_the_open_folder_appear()
    {
        await using var f = await FolderFixture.OpenAsync();
        var fate = await f.FolderAsync("Fate");
        var saber = await f.FolderAsync("Saber", fate);
        await f.PutAsync(saber, f.Files[0]);
        await f.OpenFolderAsync("Fate", 1);
        await f.Host.Folders.AddFilesAsync(fate, [f.Files[1]], null, TestContext.Current.CancellationToken);
        await f.ShowsAsync(2);
    }

    [AvaloniaFact]
    public async Task Shift_Del_takes_the_selection_out_of_the_open_folder_and_keeps_what_is_in_a_subfolder()
    {
        await using var f = await FolderFixture.OpenAsync();
        var fate = await f.FolderAsync("Fate");
        var saber = await f.FolderAsync("Saber", fate);
        await f.PutAsync(fate, f.Files[0], f.Files[1], f.Files[2]);
        await f.PutAsync(saber, f.Files[2], f.Files[3]);
        await f.OpenFolderAsync("Fate", 4);

        Select(f, 0, 1, 2, 3);
        var menu = Tiles(f).ContextMenu!;
        menu.Open(Tiles(f));
        Dispatcher.UIThread.RunJobs();
        var item = menu.Items.OfType<MenuItem>().Single(i => i.Name == "RemoveFromFolderMenuItem");
        Assert.True(item.IsVisible);
        Assert.Equal(Strings.FoldersRemoveFrom, item.Header);
        menu.Close();
        Tiles(f).ContainerFromIndex(0)!.Focus(NavigationMethod.Tab);
        ShiftDel(f);
        await f.SettledAsync();
        await f.ShowsAsync(2);
        Assert.Empty(In(f, fate));
        Assert.Equal([f.Files[2], f.Files[3]], In(f, saber));
        var shown = Enumerable.Range(0, 2).Select(f.Page.Grid!.Items.IdAt).Order();
        Assert.Equal([f.Files[2], f.Files[3]], shown);
        var toast = f.Toasts.Shown[^1];
        Assert.Equal("Removed 3 files from Fate. 2 files stay here, because they are in a subfolder.", toast.Text);
        Assert.Equal(6, f.Query("SELECT count(*) FROM files WHERE status <> 'trashed'"));

        await toast.Actions.Single().Run();
        await f.SettledAsync();
        await f.ShowsAsync(4);
        Assert.Equal([f.Files[0], f.Files[1], f.Files[2]], In(f, fate));
    }

    [AvaloniaFact]
    public async Task Shift_Del_on_files_of_a_subfolder_only_says_that_they_stay()
    {
        await using var f = await FolderFixture.OpenAsync();
        var fate = await f.FolderAsync("Fate");
        var saber = await f.FolderAsync("Saber", fate);
        await f.PutAsync(saber, f.Files[0]);
        await f.OpenFolderAsync("Fate", 1);
        Select(f, 0);
        ShiftDel(f);
        await f.SettledAsync();
        Assert.Equal("1 file stays here, because it is in a subfolder.", f.Toasts.Shown[^1].Text);
        Assert.Empty(f.Toasts.Shown[^1].Actions);
        Assert.Single(f.Page.Grid!.Items);
    }

    [AvaloniaFact]
    public async Task Shift_Del_does_nothing_without_an_open_folder_and_Del_still_trashes()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.ShowsAsync(6);
        var fate = await f.FolderAsync("Fate");
        await f.PutAsync(fate, f.Files[0], f.Files[1]);
        var toasts = f.Toasts.Shown.Count;
        Select(f, 0);
        ShiftDel(f);
        await f.SettledAsync();
        Assert.Equal(toasts, f.Toasts.Shown.Count);
        Assert.Equal(2, f.Query("SELECT count(*) FROM folder_files"));
        Assert.Equal(6, f.Query("SELECT count(*) FROM files WHERE status <> 'trashed'"));

        await f.OpenFolderAsync("Fate", 2);
        Select(f, 0);
        f.Press(Key.Delete, PhysicalKey.Delete);
        await f.UntilAsync(() => f.Query("SELECT count(*) FROM files WHERE status = 'trashed'") == 1);
        Assert.Equal(2, f.Query("SELECT count(*) FROM folder_files"));
    }

    [AvaloniaFact]
    public async Task Closing_the_library_with_the_picker_open_adds_nothing()
    {
        await using var f = await FolderFixture.OpenAsync();
        await f.ShowsAsync(6);
        await f.FolderAsync("Fate");
        Select(f, 0);
        var closed = new TaskCompletionSource();
        f.Dialogs.OnFolderPicker = vm =>
        {
            vm.Closed += _ => closed.TrySetResult();
            return closed.Task;
        };
        f.Press(Key.F, PhysicalKey.F);
        var vm = Assert.Single(f.Dialogs.FolderPickers);
        await f.CloseAsync();
        Assert.True(vm.IsClosed);
        Assert.Null(vm.Chosen);
        Assert.Equal(0, f.Query("SELECT count(*) FROM folder_files"));
        Assert.Empty(f.Toasts.Shown);
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task The_window_keeps_the_keys_in_the_box(string variant)
    {
        await using var f = await FolderFixture.OpenAsync(0, variant);
        var fate = await f.FolderAsync("Fate");
        await f.FolderAsync("Saber", fate);
        await f.FolderAsync("Rin", fate);
        await f.FolderAsync("Photos");
        var vm = new FolderPickerViewModel(() => f.Host.Folders.Tree, [], 3);
        var dialog = new FolderPickerDialog { DataContext = vm, RequestedThemeVariant = f.Window.RequestedThemeVariant };
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        var box = dialog.GetVisualDescendants().OfType<TextBox>().Single();
        Assert.True(box.IsFocused);

        void Press(Key key, PhysicalKey physical)
        {
            dialog.KeyPress(key, RawInputModifiers.None, physical, null);
            if (!vm.IsClosed) dialog.KeyRelease(key, RawInputModifiers.None, physical, null);   // Enter closes it
            Dispatcher.UIThread.RunJobs();
        }

        dialog.KeyTextInput("Fa");
        Dispatcher.UIThread.RunJobs();
        Press(Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal(1, vm.SelectedIndex);
        Assert.True(box.IsFocused);
        var frame = Snapshots.Capture(dialog, variant == "dark" ? "folder-picker" : "folder-picker-light");
        Assert.True(Snapshots.DistinctColors(frame) >= 4);
        Press(Key.Enter, PhysicalKey.Enter);
        Assert.True(vm.IsClosed);
        Assert.Equal("Fate/Saber", vm.Chosen!.Label);

        var again = new FolderPickerViewModel(() => f.Host.Folders.Tree, [], 1);
        var other = new FolderPickerDialog { DataContext = again };
        other.Show();
        Dispatcher.UIThread.RunJobs();
        other.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(again.IsClosed);
        Assert.Null(again.Chosen);
    }

    // A row is indented, and named alone, only where its parent stands above it.
    [AvaloniaFact]
    public async Task Rows_are_indented_only_under_their_parent()
    {
        await using var f = await FolderFixture.OpenAsync(0);
        var fate = await f.FolderAsync("Fate");
        var saber = await f.FolderAsync("Saber", fate);
        await f.FolderAsync("Rin", fate);
        (string, int, bool)[] Shown(FolderPickerViewModel vm) => [.. vm.Rows.Select(r => (r.Name, r.Depth, r.HasRowsBelow))];

        var vm = new FolderPickerViewModel(() => f.Host.Folders.Tree, [], 1);
        Assert.Equal([("Fate", 0, true), ("Saber", 1, false), ("Rin", 1, false)], Shown(vm));
        Assert.Equal(["Fate", "Fate/Saber", "Fate/Rin"], vm.Rows.Select(r => r.Label));

        // The last used folder stands first, out of the tree, with its whole path.
        var used = new FolderPickerViewModel(() => f.Host.Folders.Tree, [saber], 1);
        Assert.Equal([("Fate/Saber", 0, false), ("Fate", 0, true), ("Rin", 1, false)], Shown(used));

        vm.Text = "rin";
        Assert.Equal("Fate/Rin", vm.Rows[0].Name);
        Assert.Equal(0, vm.Rows[0].Depth);
    }
}
