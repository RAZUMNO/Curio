using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Jobs;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

/// <summary>A shell with an open temp library and fake dialogs, clipboard and toasts.</summary>
internal sealed class ImportFixture : IAsyncDisposable
{
    private readonly HostFixture _host = new();

    public ImportFixture(IUiDispatcher? dispatcher = null)
    {
        Settings = new AppSettingsStore(Path.Combine(_host.Tmp.Path, "settings.json"));
        Shell = new ShellViewModel(dispatcher ?? ImmediateUiDispatcher.Instance, Dialogs, Settings, _host.Platform(), Toasts, clipboard: Clipboard)
        {
            OpenForTests = (r, progress, ct) => LibraryHost.OpenAsync(r, _host.Platform(), progress, ct, _host.Options()),
        };
    }

    public FakeDialogService Dialogs { get; } = new() { ImportAnswer = true };

    public FakeClipboardFiles Clipboard { get; } = new();

    public FakeToastService Toasts { get; } = new();

    public AppSettingsStore Settings { get; }

    public ShellViewModel Shell { get; }

    public LibraryPageViewModel Page => (LibraryPageViewModel)Shell.CurrentPage!;

    public ImportCommandsViewModel Import => Page.Import!;

    public string Source => Path.Combine(_host.Tmp.Path, "src");

    public Task OpenAsync() => Shell.OpenLibraryAsync(new HostOpenRequest(_host.Root, true));

    public Task OpenExistingAsync() => Shell.OpenLibraryAsync(new HostOpenRequest(_host.Root, false));

    public string Write(string relative)
    {
        var path = Path.Combine(Source, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, relative);
        return path;
    }

    /// <summary>Every enqueued job's payload, batch by batch.</summary>
    public async Task<List<List<ImportJobPayload>>> BatchesAsync()
    {
        var jobs = Page.Host!.Jobs;
        var batches = new List<List<ImportJobPayload>>();
        foreach (var id in await jobs.ListOpenBatchIdsAsync())
        {
            batches.Add([.. (await jobs.ListBatchAsync(id)).Select(j => JsonSerializer.Deserialize(j.Payload, JobJson.Default.ImportJobPayload)!)]);
        }

        return batches;
    }

    public List<string> Rows(string sql) => _host.Rows(sql);

    public async ValueTask DisposeAsync()
    {
        await Shell.CloseLibraryAsync();
        Shell.Dispose();
        _host.Dispose();
    }
}

public class ImportCommandsTests
{
    [Fact]
    public async Task Add_files_opens_dialog_and_enqueues()
    {
        await using var f = new ImportFixture();
        await f.OpenAsync();
        var a = f.Write("a.png");
        f.Dialogs.FileAnswers.Enqueue([a]);
        f.Dialogs.ImportDialog = async vm =>
        {
            await vm.ScanFinished;
            vm.DeleteOriginals = true;
            return true;
        };

        await f.Import.AddFilesCommand.ExecuteAsync(null);

        Assert.Single(f.Dialogs.ImportDialogs);
        Assert.Equal([new ImportJobPayload(a, "a.png", true)], Assert.Single(await f.BatchesAsync()));
        Assert.True(f.Settings.Load().DeleteOriginals);
        Assert.Equal(RightPaneTab.Jobs, f.Page.RightPane.SelectedTab);
    }

    [Fact]
    public async Task Unticking_the_recycle_box_keeps_the_originals_and_is_remembered()
    {
        await using var f = new ImportFixture();
        f.Settings.Save(f.Settings.Load() with { DeleteOriginals = true });
        await f.OpenAsync();
        var a = f.Write("a.png");
        f.Dialogs.FileAnswers.Enqueue([a]);
        f.Dialogs.ImportDialog = async vm =>
        {
            await vm.ScanFinished;
            Assert.True(vm.DeleteOriginals);
            vm.DeleteOriginals = false;
            return true;
        };

        await f.Import.AddFilesCommand.ExecuteAsync(null);

        Assert.Equal([new ImportJobPayload(a, "a.png", false)], Assert.Single(await f.BatchesAsync()));
        Assert.False(f.Settings.Load().DeleteOriginals);
    }

    [Fact]
    public async Task A_batch_being_enqueued_when_the_library_closes_goes_in_whole()
    {
        await using var f = new ImportFixture();
        await f.OpenAsync();
        string[] files = [.. Enumerable.Range(0, 1_500).Select(i => f.Write($"f{i:0000}.png"))];
        var host = f.Page.Host!;
        using var release = new ManualResetEventSlim();
        var held = Task.CompletedTask;
        f.Dialogs.ImportDialog = async vm =>
        {
            await vm.ScanFinished;
            vm.DeleteOriginals = true;   // saved on the way to the enqueue: the test's signal
            held = host.Session.Db.Writer.RunAsync((_, _) => release.Wait(TimeSpan.FromSeconds(30)), TestContext.Current.CancellationToken);
            return true;
        };
        var importing = f.Import.ImportPathsAsync(files);
        await JobsFixture.WaitAsync(() => f.Settings.Load().DeleteOriginals, "the dialog to be accepted");
        await Task.Delay(100, TestContext.Current.CancellationToken);

        var closing = f.Shell.CloseLibraryAsync();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(closing.IsCompleted, "the close did not wait for the batch");
        release.Set();
        await held;
        await closing;
        await importing;

        Assert.Equal(["1500"], f.Rows("SELECT COUNT(*) FROM jobs"));
    }

    [Fact]
    public async Task A_batch_that_is_only_partly_added_says_so_and_shows_the_jobs()
    {
        await using var f = new ImportFixture();
        await f.OpenAsync();
        string[] files = [.. Enumerable.Range(0, 1_500).Select(i => f.Write($"f{i:0000}.png"))];
        await f.Page.Host!.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "CREATE TRIGGER full BEFORE INSERT ON jobs WHEN (SELECT COUNT(*) FROM jobs) >= 1000 BEGIN SELECT RAISE(ABORT, 'full'); END";
            return cmd.ExecuteNonQuery();
        }, TestContext.Current.CancellationToken);

        await f.Import.ImportPathsAsync(files);

        Assert.Equal(RightPaneTab.Jobs, f.Page.RightPane.SelectedTab);
        var prefix = string.Format(Strings.ToastImportPartial, "");
        Assert.Contains(f.Toasts.Shown, t => t.Text.StartsWith(prefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cancelled_dialog_enqueues_and_saves_nothing()
    {
        await using var f = new ImportFixture();
        await f.OpenAsync();
        f.Dialogs.FileAnswers.Enqueue([f.Write("a.png")]);
        f.Dialogs.ImportDialog = async vm =>
        {
            await vm.ScanFinished;
            vm.DeleteOriginals = true;
            return false;
        };

        await f.Import.AddFilesCommand.ExecuteAsync(null);

        Assert.Empty(await f.BatchesAsync());
        Assert.False(f.Settings.Load().DeleteOriginals);
        Assert.True(Assert.Single(f.Dialogs.ImportDialogs).CancellationToken.IsCancellationRequested);
        Assert.Equal(RightPaneTab.Info, f.Page.RightPane.SelectedTab);
    }

    [Fact]
    public async Task Add_folder_scans_recursively()
    {
        await using var f = new ImportFixture();
        await f.OpenAsync();
        var a = f.Write("a.png");
        var b = f.Write("sub/deeper/b.png");
        f.Dialogs.FolderAnswers.Enqueue(f.Source);

        await f.Import.AddFolderCommand.ExecuteAsync(null);

        Assert.Equal([Strings.ImportFolderTitle], f.Dialogs.FolderTitles);
        Assert.Equal([a, b], Assert.Single(await f.BatchesAsync()).Select(p => p.SourcePath));
    }

    [Fact]
    public async Task Paste_with_files_imports()
    {
        await using var f = new ImportFixture();
        await f.OpenAsync();
        var a = f.Write("a.png");
        f.Clipboard.Files = [a];

        await f.Import.PasteCommand.ExecuteAsync(null);

        Assert.Equal([a], Assert.Single(await f.BatchesAsync()).Select(p => p.SourcePath));
    }

    [Fact]
    public async Task Paste_without_files_does_nothing()
    {
        await using var f = new ImportFixture();
        await f.OpenAsync();

        await f.Import.PasteCommand.ExecuteAsync(null);

        Assert.Equal(1, f.Clipboard.Reads);
        Assert.Empty(f.Dialogs.ImportDialogs);
        Assert.Empty(f.Toasts.Shown);
        Assert.Empty(await f.BatchesAsync());
    }

    [Fact]
    public async Task Picker_items_without_local_path_toast()
    {
        await using var f = new ImportFixture();
        await f.OpenAsync();
        var a = f.Write("a.png");
        f.Dialogs.FileAnswers.Enqueue(["", a, ""]);   // an item without a local path comes back as ""
        f.Dialogs.FileAnswers.Enqueue([""]);

        await f.Import.AddFilesCommand.ExecuteAsync(null);
        await f.Import.AddFilesCommand.ExecuteAsync(null);

        Assert.Equal([a], Assert.Single(await f.BatchesAsync()).Select(p => p.SourcePath));
        Assert.Single(f.Dialogs.ImportDialogs);   // nothing usable: no dialog
        Assert.Equal([string.Format(Strings.ToastFilesSkipped, 2), Strings.ToastFileSkippedOne], f.Toasts.Shown.Select(t => t.Text));
    }

    [Fact]
    public async Task Closing_the_library_cancels_the_dialog_and_every_entry_point()
    {
        await using var f = new ImportFixture();
        await f.OpenAsync();
        var import = f.Import;
        var a = f.Write("a.png");
        var shown = new TaskCompletionSource();
        var answer = new TaskCompletionSource<bool>();
        f.Dialogs.ImportDialog = async vm =>
        {
            await vm.ScanFinished;
            vm.Cancelled += () => answer.TrySetResult(true);   // even a dialog that answers "Import" now changes nothing
            shown.SetResult();
            return await answer.Task;
        };
        var importing = import.ImportPathsAsync([a]);
        await shown.Task;

        await f.Shell.CloseLibraryAsync();
        await importing;
        f.Clipboard.Files = [a];
        await import.AddFilesCommand.ExecuteAsync(null);
        await import.AddFolderCommand.ExecuteAsync(null);
        await import.PasteCommand.ExecuteAsync(null);
        await import.ImportPathsAsync([a]);

        Assert.Single(f.Dialogs.ImportDialogs);
        Assert.Equal(0, f.Dialogs.FilePicks);
        Assert.Equal(0, f.Clipboard.Reads);
        Assert.Empty(f.Dialogs.FolderTitles);
        Assert.False(f.Settings.Load().DeleteOriginals);
        await f.OpenExistingAsync();
        Assert.Empty(await f.BatchesAsync());
    }

    [Fact]
    public void Demo_library_offers_no_import()
    {
        using var shell = UiTestHarness.DemoShell(3);

        var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);

        Assert.Null(page.Import);
    }

    private static async Task<MainWindow> ShowAsync(ImportFixture f)
    {
        await f.OpenAsync();
        var window = new MainWindow { DataContext = f.Shell };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static async Task WaitForDialogsAsync(ImportFixture f, int count)
    {
        for (var i = 0; i < 500 && (f.Dialogs.ImportDialogs.Count < count || f.Page.RightPane.SelectedTab != RightPaneTab.Jobs); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [AvaloniaFact]
    public async Task Drop_enqueues_one_batch()
    {
        await using var f = new ImportFixture(AvaloniaUiDispatcher.Instance);   // the Jobs panel posts from a worker
        var window = await ShowAsync(f);
        try
        {
            var a = f.Write("a.png");
            var b = f.Write("folder/b.png");
            var data = new DataTransfer();
            data.Add(DataTransferItem.CreateFile(await window.StorageProvider.TryGetFileFromPathAsync(new Uri(a))));
            data.Add(DataTransferItem.CreateFile(await window.StorageProvider.TryGetFolderFromPathAsync(new Uri(Path.GetDirectoryName(b)!))));
            var page = UiTestHarness.LibraryPageOf(window);
            var highlight = page.FindControl<Border>("DropHighlight")!;
            var point = new Point(window.Width / 2, window.Height / 2);

            window.DragDrop(point, RawDragEventType.DragEnter, data, DragDropEffects.Copy | DragDropEffects.Move);
            window.DragDrop(point, RawDragEventType.DragOver, data, DragDropEffects.Copy | DragDropEffects.Move);
            Dispatcher.UIThread.RunJobs();
            Assert.True(highlight.IsEffectivelyVisible);
            Snapshots.Capture(window, "import-drop-highlight");
            window.DragDrop(point, RawDragEventType.Drop, data, DragDropEffects.Copy | DragDropEffects.Move);
            Assert.False(highlight.IsVisible);
            await WaitForDialogsAsync(f, 1);

            Assert.Equal([a, b], Assert.Single(await f.BatchesAsync()).Select(p => p.SourcePath));
        }
        finally
        {
            await f.Shell.CloseLibraryAsync();   // first: closing a window with an open library only starts the close
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Keys_import_and_leave_text_boxes_alone()
    {
        await using var f = new ImportFixture(AvaloniaUiDispatcher.Instance);   // the Jobs panel posts from a worker
        var window = await ShowAsync(f);
        try
        {
            var a = f.Write("a.png");
            f.Clipboard.Files = [a];
            var box = new TextBox();
            var page = UiTestHarness.LibraryPageOf(window);
            page.FindControl<ContentControl>("SearchSlot")!.Content = box;
            Dispatcher.UIThread.RunJobs();
            box.Focus();

            window.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, f.Clipboard.Reads);

            page.GetVisualDescendants().OfType<StateButton>().First(b => b.Classes.Contains("place")).Focus();
            window.KeyPress(Key.O, RawInputModifiers.Control, PhysicalKey.O, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, f.Dialogs.FilePicks);
            window.KeyPress(Key.O, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.O, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal([Strings.ImportFolderTitle], f.Dialogs.FolderTitles);
            window.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, null);
            await WaitForDialogsAsync(f, 1);

            Assert.Equal([a], Assert.Single(await f.BatchesAsync()).Select(p => p.SourcePath));
            var buttons = window.GetVisualDescendants().OfType<Button>().Where(x => x.IsEffectivelyVisible).ToList();
            Assert.Single(buttons, x => x.Name == "AddFilesButton");
            var menu = Assert.IsType<MenuFlyout>(Assert.Single(buttons, x => x.Name == "AddMoreButton").Flyout);
            Assert.Equal([Strings.ImportAddFiles, Strings.ImportAddFolder], menu.Items.OfType<MenuItem>().Select(i => i.Header));
            Snapshots.Capture(window, "import-sidebar");
        }
        finally
        {
            await f.Shell.CloseLibraryAsync();   // first: closing a window with an open library only starts the close
            window.Close();
        }
    }
}
