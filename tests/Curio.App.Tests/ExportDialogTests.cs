using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Tags;
using Curio.Data.Export;
using Curio.Data.Tags;
using Xunit;

namespace Curio.App.Tests;

public class ExportDialogTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string F(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    private static ExportViewModel Dialog(FolderFixture f, IReadOnlyList<long>? files = null, long? folder = null) =>
        new(f.Host, f.Page.Ui, new ExportSource(files ?? (folder is null ? f.Files : null), folder)) { FreeSpace = _ => 1L << 40 };

    private static string Target(FolderFixture f, string name = "out") =>
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(f.SettingsPath)!, name)).FullName;

    private static async Task ReadyAsync(FolderFixture f, ExportViewModel vm)
    {
        await f.UntilAsync(() => !vm.IsPending, "the preview");
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task<ExportViewModel> OpenedByAsync(FolderFixture f, Action ask)
    {
        var shown = new TaskCompletionSource<ExportViewModel>();
        var release = new TaskCompletionSource();
        f.Dialogs.ExportDialog = vm =>
        {
            shown.TrySetResult(vm);
            return release.Task;
        };
        ask();
        await f.UntilAsync(() => shown.Task.IsCompleted, "the export dialog");
        release.SetResult();
        return await shown.Task;
    }

    private static Window Show(ExportViewModel vm, ThemeVariant? variant = null)
    {
        var dialog = new ExportDialog { DataContext = vm };
        if (variant is not null) dialog.RequestedThemeVariant = variant;
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        return dialog;
    }

    private static T Named<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    [AvaloniaFact]
    public async Task The_grid_menu_and_Ctrl_E_export_the_selection_in_grid_order()
    {
        await using var f = await FolderFixture.OpenAsync();
        var grid = f.Page.Grid!;
        var list = f.Named<ListBox>("Tiles");
        var item = list.ContextMenu!.Items.OfType<MenuItem>().Single(m => m.Name == "ExportMenuItem");
        Assert.Equal(Strings.GridExport, item.Header);
        Assert.Equal(new KeyGesture(Key.E, KeyModifiers.Control), item.InputGesture);
        Assert.False(grid.ExportCommand!.CanExecute(null));

        grid.Selection.Select(3);
        grid.Selection.Select(1);
        Assert.True(grid.ExportCommand.CanExecute(null));
        var vm = await OpenedByAsync(f, () =>
        {
            f.Window.UpdateLayout();
            list.ContainerFromIndex(1)!.Focus(NavigationMethod.Tab);
            f.Press(Key.E, PhysicalKey.E, RawInputModifiers.Control);
        });

        Assert.Equal([grid.Items.IdAt(1), grid.Items.IdAt(3)], vm.Source.Files);
        Assert.False(vm.IsFolder);
    }

    [AvaloniaFact]
    public async Task Export_is_not_offered_in_the_Trash()
    {
        await using var f = await FolderFixture.OpenAsync();
        f.Page.Grid!.Selection.Select(0);
        await f.Page.Grid.Commands.TrashSelectedAsync();
        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "trash");
        await f.UntilAsync(() => f.Page.Grid.IsTrashView && f.Page.Grid.Items.Count == 1);
        f.Page.Grid.Selection.Select(0);

        Assert.False(f.Page.Grid.ExportCommand!.CanExecute(null));
        var list = f.Named<ListBox>("Tiles");
        list.ContextMenu!.Open(list);
        Dispatcher.UIThread.RunJobs();
        Assert.False(list.ContextMenu.Items.OfType<MenuItem>().Single(m => m.Name == "ExportMenuItem").IsVisible);
        list.ContextMenu.Close();
    }

    [AvaloniaFact]
    public async Task A_folders_menu_exports_the_folder_with_its_subfolders_ticked()
    {
        await using var f = await FolderFixture.OpenAsync();
        var folder = await f.FolderAsync("Fate");
        await f.PutAsync(folder, f.Files[0]);
        f.Tree.Cursor = f.Row("Fate");
        var tree = f.Window.GetVisualDescendants().OfType<FolderTree>().Single();
        var menu = tree.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "FolderList").ContextMenu!;
        var item = menu.Items.OfType<MenuItem>().Single(m => m.Name == "ExportFolderItem");
        Assert.Equal(Strings.GridExport, item.Header);

        var vm = await OpenedByAsync(f, () => f.Tree.ExportCommand.Execute(null));

        Assert.Equal(folder, vm.Source.Folder);
        Assert.Null(vm.Source.Files);
        Assert.True(vm.IsFolder);
        Assert.True(vm.Subfolders);
    }

    [AvaloniaFact]
    public async Task The_dialog_has_its_parts_with_the_text_file_box_off()
    {
        await using var f = await FolderFixture.OpenAsync(files: 2);
        await f.Host.Tags.EnsureTagAsync(new TagRequest(new TagRef("artist", "wlop"), "wlop"), Ct);
        var vm = Dialog(f);
        var window = Show(vm);
        try
        {
            Assert.False(Named<CheckBox>(window, "TextFilesBox").IsChecked);
            Assert.False(Named<CheckBox>(window, "SubfoldersBox").IsVisible);
            Assert.Equal("{name}", Named<TextBox>(window, "PatternBox").Text);
            Assert.Equal(["{name}", "{rating}", "{number}", "{date}", "{hash}", "{md5}"], vm.Tokens.Take(6));
            Assert.Contains("{artist}", vm.Tokens);
            Assert.DoesNotContain("{}", vm.Tokens);
            Assert.False(vm.CanExport);   // no target
            Assert.False(Named<Button>(window, "ExportButton").IsEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(false, "ChooseButton")]
    [InlineData(true, "ExportButton")]
    public async Task The_dialog_opens_on_what_is_left_to_do(bool chosen, string focused)
    {
        await using var f = await FolderFixture.OpenAsync(files: 2);
        var vm = Dialog(f);
        if (chosen) vm.Target = Target(f);
        var window = Show(vm);
        try
        {
            await ReadyAsync(f, vm);

            Assert.Same(Named<Button>(window, focused), window.FocusManager!.GetFocusedElement());
            Assert.Contains("enter", Named<Button>(window, focused).Classes);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_first_names_stand_on_the_text_column()
    {
        await using var f = await FolderFixture.OpenAsync(files: 2);
        var vm = Dialog(f);
        vm.Target = Target(f);
        var window = Show(vm);
        try
        {
            await ReadyAsync(f, vm);
            double Left(TextBlock t) => t.TranslatePoint(new Avalonia.Point(t.Padding.Left, 0), window)!.Value.X;
            var caption = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == Strings.ExportPreview);
            var names = Named<ItemsControl>(window, "PreviewList").GetVisualDescendants().OfType<TextBlock>().ToList();

            Assert.NotEmpty(names);
            Assert.All(names, n => Assert.Equal(Left(caption), Left(n)));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task A_token_goes_in_at_the_caret()
    {
        await using var f = await FolderFixture.OpenAsync(files: 1);
        var vm = Dialog(f);
        var window = Show(vm);
        try
        {
            var box = Named<TextBox>(window, "PatternBox");
            box.Text = "a-b";
            box.CaretIndex = 2;
            box.SelectionStart = box.SelectionEnd = 2;
            var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "{number}");
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("a-{number}b", vm.Pattern);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_preview_shows_five_names_the_count_and_the_sizes_and_follows_typing_after_200_ms()
    {
        await using var f = await FolderFixture.OpenAsync(files: 7);
        var waits = new List<TimeSpan>();
        var ui = new UiContext(AvaloniaUiDispatcher.Instance, f.Dialogs, f.Toasts, f.Page.Ui.AppSettings)
        {
            Delay = (span, _) =>
            {
                lock (waits) waits.Add(span);
                return Task.CompletedTask;
            },
        };
        var vm = new ExportViewModel(f.Host, ui, new ExportSource(f.Files, null));
        vm.FreeSpace = _ => 5L << 30;
        vm.Target = Target(f);
        vm.Pattern = "x{number}";
        await ReadyAsync(f, vm);

        Assert.Equal(["x1.png", "x2.png", "x3.png", "x4.png", "x5.png"], vm.Preview);
        Assert.Equal(F(Strings.ExportFilesMany, 7, InspectorViewModel.Size(7000)), vm.Summary);
        Assert.Equal(F(Strings.ExportFree, InspectorViewModel.Size(5L << 30)), vm.FreeText);
        Assert.True(vm.CanExport);
        lock (waits) Assert.All(waits, w => Assert.Equal(TimeSpan.FromMilliseconds(200), w));
        lock (waits) Assert.NotEmpty(waits);
    }

    [AvaloniaFact]
    public async Task A_late_preview_is_dropped_and_it_is_made_off_the_UI_thread()
    {
        await using var f = await FolderFixture.OpenAsync(files: 1);
        var vm = Dialog(f);
        var first = new TaskCompletionSource();
        var reached = new TaskCompletionSource();
        var ui = Environment.CurrentManagedThreadId;
        var threads = new List<int>();
        var calls = 0;
        vm.Computed = () =>
        {
            lock (threads) threads.Add(Environment.CurrentManagedThreadId);
            if (Interlocked.Increment(ref calls) != 1) return Task.CompletedTask;
            reached.SetResult();
            return first.Task;
        };
        vm.Target = Target(f);
        await f.UntilAsync(() => reached.Task.IsCompleted, "the first preview");
        vm.Pattern = "second";
        await ReadyAsync(f, vm);
        Assert.Equal(["second.png"], vm.Preview);

        first.SetResult();
        await vm.Running;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(["second.png"], vm.Preview);
        lock (threads) Assert.DoesNotContain(ui, threads);
    }

    [AvaloniaTheory]
    [InlineData("{artst}", nameof(Strings.ExportPatternUnknown))]
    [InlineData("{name", nameof(Strings.ExportPatternUnclosedToken))]
    [InlineData("[{name}", nameof(Strings.ExportPatternUnclosedBracket))]
    [InlineData("{name}]", nameof(Strings.ExportPatternStray))]
    [InlineData("a}", nameof(Strings.ExportPatternStray))]
    [InlineData("[a[{name}]]", nameof(Strings.ExportPatternNested))]
    [InlineData("  ", nameof(Strings.ExportPatternEmpty))]
    public async Task A_pattern_error_is_said_in_words_and_disables_Export(string pattern, string key)
    {
        await using var f = await FolderFixture.OpenAsync(files: 1);
        var vm = Dialog(f);
        vm.Target = Target(f);
        await ReadyAsync(f, vm);
        Assert.True(vm.CanExport);

        vm.Pattern = pattern;

        Assert.False(vm.CanExport);
        var format = Strings.ResourceManager.GetString(key, Strings.Culture)!;
        Assert.NotNull(vm.PatternError);
        Assert.StartsWith(format.Split("{0}")[0], vm.PatternError, StringComparison.Ordinal);
        if (pattern == "{artst}") Assert.Equal("There is no \"{artst}\".", vm.PatternError);
        await ReadyAsync(f, vm);
        Assert.Empty(vm.Preview);
    }

    [AvaloniaFact]
    public async Task A_wrong_target_is_said_and_disables_Export()
    {
        await using var f = await FolderFixture.OpenAsync(files: 1);
        var vm = Dialog(f);
        var file = Path.Combine(Target(f), "a.txt");
        File.WriteAllText(file, "x");
        foreach (var (target, text) in new (string, string)[]
                 {
                     (Path.Combine(Target(f), "nowhere"), Strings.ExportTargetMissing),
                     (file, Strings.ExportTargetNotAFolder),
                     (f.Host.Session.Layout.LibraryRoot, Strings.ExportTargetInLibrary),
                 })
        {
            vm.Target = target;
            await ReadyAsync(f, vm);
            Assert.Equal(text, vm.TargetError);
            Assert.False(vm.CanExport);
        }

        vm.Target = Target(f);
        await ReadyAsync(f, vm);
        Assert.Null(vm.TargetError);
        Assert.True(vm.CanExport);
    }

    [AvaloniaFact]
    public async Task Too_little_space_disables_Export()
    {
        await using var f = await FolderFixture.OpenAsync(files: 1);
        var vm = Dialog(f);
        vm.FreeSpace = _ => 999;
        vm.Target = Target(f);
        await ReadyAsync(f, vm);

        Assert.Equal(Strings.ExportNoSpace, vm.SpaceError);
        Assert.False(vm.CanExport);
    }

    [AvaloniaFact]
    public async Task With_nothing_to_write_Export_is_disabled()
    {
        await using var f = await FolderFixture.OpenAsync(files: 1);
        var folder = await f.FolderAsync("Empty");
        var vm = Dialog(f, folder: folder);
        vm.Target = Target(f);
        await ReadyAsync(f, vm);

        Assert.Equal(Strings.ExportNothing, vm.Summary);
        Assert.False(vm.CanExport);
    }

    [AvaloniaFact]
    public async Task Include_subfolders_changes_what_is_exported()
    {
        await using var f = await FolderFixture.OpenAsync(files: 2);
        var top = await f.FolderAsync("Top");
        var sub = await f.FolderAsync("Sub", top);
        await f.PutAsync(top, f.Files[0]);
        await f.PutAsync(sub, f.Files[1]);
        var vm = Dialog(f, folder: top);
        vm.Target = Target(f);
        await ReadyAsync(f, vm);
        Assert.Equal(2, vm.Preview.Count);

        vm.Subfolders = false;
        await ReadyAsync(f, vm);

        Assert.Single(vm.Preview);
    }

    [AvaloniaFact]
    public async Task Choose_takes_the_picked_folder()
    {
        await using var f = await FolderFixture.OpenAsync(files: 1);
        var vm = Dialog(f);
        var target = Target(f);
        f.Dialogs.FolderAnswers.Enqueue(target);

        await vm.ChooseCommand.ExecuteAsync(null);

        Assert.Equal(target, vm.Target);
        Assert.Equal(Strings.ExportChooseTitle, f.Dialogs.FolderTitles[^1]);
    }

    [AvaloniaFact]
    public async Task Reset_puts_back_the_name_and_the_pattern_is_remembered_at_Export()
    {
        await using var f = await FolderFixture.OpenAsync(files: 1);
        var store = new AppSettingsStore(f.SettingsPath);
        var vm = Dialog(f);
        vm.Pattern = "{date}";
        vm.ResetCommand.Execute(null);
        Assert.Equal("{name}", vm.Pattern);
        vm.Pattern = "{date}-{number}";
        vm.Target = Target(f);
        await ReadyAsync(f, vm);
        Assert.Equal("{name}", store.Load().ExportPattern);   // not before Export

        await vm.ExportAsync();

        Assert.Equal("{date}-{number}", store.Load().ExportPattern);
        Assert.Equal("{date}-{number}", Dialog(f).Pattern);
    }

    [AvaloniaFact]
    public async Task Settings_without_a_pattern_give_the_name()
    {
        await using var f = await FolderFixture.OpenAsync(files: 1);
        File.WriteAllText(f.SettingsPath, "{}");

        Assert.Equal("{name}", Dialog(f).Pattern);
    }

    [AvaloniaFact]
    public async Task Export_closes_the_dialog_shows_the_Jobs_panel_and_says_it_started()
    {
        await using var f = await FolderFixture.OpenAsync(files: 1);
        var target = Target(f);
        f.Page.RightPane.SelectedTab = RightPaneTab.Info;
        f.Page.Grid!.Selection.Select(0);
        f.Dialogs.ExportDialog = async vm =>
        {
            vm.FreeSpace = _ => 1L << 40;
            vm.Target = target;
            await ReadyAsync(f, vm);
            await vm.ExportAsync();
            Assert.True(vm.IsClosed);
        };

        await f.Page.ShowExportAsync(new ExportSource([f.Files[0]], null));

        Assert.Equal(RightPaneTab.Jobs, f.Page.RightPane.SelectedTab);
        Assert.Equal(Strings.ExportStarted, Assert.Single(f.Toasts.Shown, t => t.Text == Strings.ExportStarted).Text);
        Assert.Equal(1, f.Query("SELECT count(*) FROM jobs WHERE type = 'export'"));
    }

    [AvaloniaFact]
    public async Task While_the_library_is_moved_it_says_that_the_export_starts_afterwards()
    {
        await using var f = await FolderFixture.OpenAsync(files: 1);
        var vm = Dialog(f);
        vm.Target = Target(f);
        using (await f.Host.Session.Maintenance.EnterExclusiveAsync(Ct))
        {
            await ReadyAsync(f, vm);
            Assert.Equal(Strings.ExportAfterMove, vm.MovingText);
            await vm.ExportAsync();
        }

        Assert.Single(f.Toasts.Shown, t => t.Text == Strings.ExportStartsAfterMove);
    }

    [AvaloniaFact]
    public async Task A_target_refused_at_Export_keeps_the_dialog_open()
    {
        await using var f = await FolderFixture.OpenAsync(files: 1);
        var target = Target(f, "gone");
        var vm = Dialog(f);
        vm.Target = target;
        await ReadyAsync(f, vm);
        Directory.Delete(target);

        await vm.ExportAsync();

        Assert.False(vm.IsClosed);
        Assert.Equal(Strings.ExportTargetMissing, vm.TargetError);
        Assert.Equal(0, f.Query("SELECT count(*) FROM jobs WHERE type = 'export'"));
    }

    [AvaloniaFact]
    public async Task Enter_that_opened_the_dialog_does_not_export_and_Escape_closes()
    {
        await using var f = await FolderFixture.OpenAsync(files: 1);
        var vm = Dialog(f);
        vm.Target = Target(f);
        await ReadyAsync(f, vm);
        var window = Show(vm);
        Named<TextBox>(window, "PatternBox").Focus();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(vm.IsClosed);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();

        Assert.True(vm.IsClosed);
        Assert.Equal(0, f.Query("SELECT count(*) FROM jobs WHERE type = 'export'"));
    }

    [AvaloniaFact]
    public async Task Closing_the_library_closes_the_dialog_and_nothing_changes_after()
    {
        await using var f = await FolderFixture.OpenAsync(files: 1);
        var vm = Dialog(f);
        var release = new TaskCompletionSource();
        var reached = new TaskCompletionSource();
        vm.Computed = () =>
        {
            reached.TrySetResult();
            return release.Task;
        };
        vm.Target = Target(f);
        await f.UntilAsync(() => reached.Task.IsCompleted);
        var closing = vm.CloseAsync();
        Assert.True(vm.IsClosed);
        Assert.False(closing.IsCompleted);   // it waits for the preview that reads the library

        release.SetResult();
        await f.UntilAsync(() => closing.IsCompleted);

        Assert.Empty(vm.Preview);
    }

    [AvaloniaFact]
    public async Task Closing_the_library_from_the_shell_closes_the_export_dialog()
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
        var shown = new TaskCompletionSource<ExportViewModel>();
        dialogs.ExportDialog = vm =>
        {
            var closed = new TaskCompletionSource();
            vm.Closed += () => closed.TrySetResult();
            shown.TrySetResult(vm);
            return closed.Task;
        };
        var showing = page.ShowExportAsync(new ExportSource([], null));
        var dialog = await shown.Task;

        var closing = shell.CloseLibraryAsync();
        var start = Environment.TickCount64;
        while (!closing.IsCompleted || !showing.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            Assert.True(Environment.TickCount64 - start < 30_000, "closing hangs");
            await Task.Delay(5, Ct);
        }

        await closing;
        Assert.True(dialog.IsClosed);
    }

    [AvaloniaFact]
    public async Task Export_dialog_snapshot()
    {
        await using var f = await FolderFixture.OpenAsync(files: 7);
        await f.Host.Tags.EnsureTagAsync(new TagRequest(new TagRef("artist", "wlop"), "wlop"), Ct);
        await f.Host.Tags.EnsureTagAsync(new TagRequest(new TagRef("series", "fate"), "fate"), Ct);
        var target = Target(f);
        foreach (var (name, variant, pattern) in new[]
                 {
                     ("export-dialog", ThemeVariant.Dark, "[{artist}/]{name} {number}"),
                     ("export-dialog-light", ThemeVariant.Light, "[{artist}/]{name} {number}"),
                     ("export-dialog-error", ThemeVariant.Dark, "{artst}"),
                 })
        {
            var vm = Dialog(f);
            vm.FreeSpace = _ => 120L << 30;
            vm.Target = "";
            var window = Show(vm, variant);
            vm.Target = target;
            vm.Pattern = pattern;
            await ReadyAsync(f, vm);
            var frame = Snapshots.Capture(window, name);
            Assert.True(Snapshots.DistinctColors(frame) >= 3);
            window.Close();
        }
    }
}
