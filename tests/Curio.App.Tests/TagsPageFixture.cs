using Avalonia.Threading;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Tags;
using Curio.Data.Tags;
using Xunit;

namespace Curio.App.Tests;

/// <summary>An open library and its page, with the real UI dispatcher: what the Tags page tests run on.</summary>
internal sealed class TagsPageFixture : IAsyncDisposable
{
    private TagsPageFixture(HostFixture files, LibraryHost host, LibraryPageViewModel page)
    {
        Files = files;
        Host = host;
        Page = page;
    }

    public HostFixture Files { get; }

    public LibraryHost Host { get; }

    public LibraryPageViewModel Page { get; }

    public TagsPageViewModel Tags => Page.TagsPage!;

    public TagGroupsViewModel Groups => Tags.GroupList;

    public FakeDialogService Dialogs => (FakeDialogService)Page.Ui.Dialogs;

    public FakeToastService Toasts => (FakeToastService)Page.Ui.Toasts;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<TagsPageFixture> OpenAsync(IUiDispatcher? dispatcher = null)
    {
        var files = new HostFixture();
        var host = await files.OpenAsync(create: true);
        var ui = new UiContext(dispatcher ?? AvaloniaUiDispatcher.Instance, new FakeDialogService(), new FakeToastService(),
            new AppSettingsStore(Path.Combine(files.Tmp.Path, "settings.json")))
        {
            Delay = (_, _) => Task.CompletedTask,
        };
        return new TagsPageFixture(files, host, new LibraryPageViewModel(host, ui));
    }

    /// <summary>A tag, with its shown form, that no file has yet.</summary>
    public Task<long> TagAsync(string name, string group = "", string? display = null) =>
        Host.Tags.EnsureTagAsync(new TagRequest(new TagRef(group, name), display ?? name), Ct);

    /// <summary>Shows the page and waits until it has read the tags.</summary>
    public async Task ShowAsync()
    {
        Page.SelectedView = Page.NavItems.Single(n => n.Key == "tags");
        await SettledAsync();
    }

    public async Task SettledAsync()
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Tags.Idle;
            await Groups.Idle;
        }

        Dispatcher.UIThread.RunJobs();
    }

    public static async Task UntilAsync(Func<bool> condition, string what = "condition")
    {
        for (var i = 0; i < 3000; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            await Task.Delay(10, Ct);
        }

        Assert.Fail("timed out waiting for " + what);
    }

    /// <summary>The list's rows, once read.</summary>
    public async Task<List<TagRowViewModel>> RowsAsync()
    {
        var rows = Enumerable.Range(0, Tags.Rows.Count).Select(i => Tags.Rows[i]).ToList();
        await UntilAsync(() => rows.All(r => r.IsLoaded), "the rows");
        return rows;
    }

    public async Task<string[]> NamesAsync() => [.. (await RowsAsync()).Select(r => r.Name)];

    public async ValueTask DisposeAsync()
    {
        await Page.CloseCountsAsync();
        await Page.TagsPage!.CloseAsync();
        await Page.Inspector!.CloseAsync();
        await Page.Jobs!.CloseAsync();
        await Page.CloseSearchAsync();
        await Page.Undo.CloseAsync();
        await Host.DisposeAsync();
        Files.Dispose();
    }
}
