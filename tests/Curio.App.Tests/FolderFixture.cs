using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Folders;

namespace Curio.App.Tests;

/// <summary>An open library with files, its page with the real UI dispatcher in a window, and the folder tree.</summary>
internal sealed class FolderFixture : IAsyncDisposable
{
    private readonly HostFixture _files = new();
    private bool _closed;

    public LibraryHost Host { get; private set; } = null!;
    public LibraryPageViewModel Page { get; private set; } = null!;
    public Window Window { get; private set; } = null!;
    public long[] Files { get; private set; } = [];

    public FolderTreeViewModel Tree => Page.Folders!;
    public SearchBarViewModel Search => Page.Search!;
    public FakeDialogService Dialogs => (FakeDialogService)Page.Ui.Dialogs;
    public FakeToastService Toasts => (FakeToastService)Page.Ui.Toasts;
    public string SettingsPath => Path.Combine(_files.Tmp.Path, "settings.json");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<FolderFixture> OpenAsync(int files = 6, string variant = "dark",
        Func<TimeSpan, CancellationToken, Task>? delay = null, int width = 1200, int height = 720)
    {
        var f = new FolderFixture();
        f.Host = await f._files.OpenAsync(create: true);
        if (files > 0) await SearchTestSupport.SeedAsync(f.Host, files);
        f.Files = [.. f._files.Rows("SELECT id FROM files ORDER BY id").Select(long.Parse)];
        var ui = new UiContext(AvaloniaUiDispatcher.Instance, new FakeDialogService(), new FakeToastService(),
            new AppSettingsStore(f.SettingsPath))
        {
            Delay = delay ?? ((_, _) => Task.CompletedTask),
        };
        f.Page = new LibraryPageViewModel(f.Host, ui);
        f.Window = new Window
        {
            Width = width, Height = height, Content = new LibraryPage { DataContext = f.Page },
            RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        f.Window.Show();
        await f.UntilAsync(() => f.Page.Grid!.CountText.Length > 0);
        return f;
    }

    public async Task UntilAsync(Func<bool> condition, string what = "condition")
    {
        var start = Environment.TickCount64;
        while (true)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            Xunit.Assert.True(Environment.TickCount64 - start < 30_000, "timed out waiting for " + what);
            await Task.Delay(5, Ct);
        }
    }

    public async Task<long> FolderAsync(string name, long? parent = null)
    {
        var change = await Host.Folders.CreateAsync(parent, name, Ct);
        Xunit.Assert.Null(change.Refusal);
        await UntilAsync(() => Host.Folders.Tree.Get(change.Folder!.Value) is not null);
        Dispatcher.UIThread.RunJobs();
        return change.Folder!.Value;
    }

    public async Task PutAsync(long folder, params long[] files) =>
        await Host.Folders.AddFilesAsync(folder, files, null, Ct);

    public long Query(string sql) => long.Parse(_files.Rows(sql).Single());

    public FolderRowViewModel Row(string name) => Tree.Rows.Single(r => r.Name == name);

    public string[] RowNames() => [.. Tree.Rows.Select(r => new string(' ', r.Depth * 2) + r.Name)];

    public T Named<T>(string name) where T : Control =>
        Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    public ListBox List => Named<ListBox>("FolderList");

    public ListBoxItem Container(string name)
    {
        Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        return Assert(List.ContainerFromItem(Row(name)));
    }

    private static ListBoxItem Assert(Control? c) => Xunit.Assert.IsType<ListBoxItem>(c);

    public void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Window.KeyPress(key, modifiers, physical, null);
        Window.KeyRelease(key, modifiers, physical, null);
        Dispatcher.UIThread.RunJobs();
    }

    public void FocusRow(string name)
    {
        var item = Container(name);
        Tree.Cursor = Row(name);
        item.Focus(NavigationMethod.Directional);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Opens the folder and waits until the grid shows this many files.</summary>
    public async Task OpenFolderAsync(string name, int files)
    {
        Tree.Open(Row(name));
        await ShowsAsync(files);
    }

    public async Task ShowsAsync(int files)
    {
        try
        {
            await UntilAsync(() => Page.Grid!.Items.Count == files);
        }
        catch (Xunit.Sdk.XunitException)
        {
            Xunit.Assert.Fail($"the grid shows {Page.Grid!.Items.Count} files, not {files}; scope {Search.Folder?.Folder}, text '{Search.Text}', sort {Search.Sort}");
        }
    }

    public async Task SettledAsync()
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (Page.FolderChanges is { } edits) await UntilAsync(() => edits.Running.IsCompleted, "folder changes");
        }

        Dispatcher.UIThread.RunJobs();
    }

    public async Task CloseAsync()
    {
        if (_closed) return;
        _closed = true;
        var closing = Task.WhenAll(Page.CloseFoldersAsync(), Page.CloseSearchAsync(), Page.Undo.CloseAsync(),
            Page.Inspector!.CloseAsync(), Page.Jobs!.CloseAsync(), Page.CloseCountsAsync());
        await UntilAsync(() => closing.IsCompleted, "closing");
        await closing;
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync();
        Window.Close();
        await Host.DisposeAsync();
        _files.Dispose();
    }
}
