using Avalonia.Threading;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Tags;
using Curio.Data.Sql;
using Curio.Data.Tags;
using static Curio.App.Tests.SearchTestSupport;

namespace Curio.App.Tests;

/// <summary>A real library with seeded files, the app's tag edits over it, and the fakes they talk to.</summary>
internal sealed class TagFixture : IAsyncDisposable
{
    private readonly HostFixture _f = new();

    public LibraryHost Host { get; private set; } = null!;
    public long[] Files { get; private set; } = [];
    public FakeDialogService Dialogs { get; } = new();
    public FakeToastService Toasts { get; } = new();
    public UndoHistory Undo { get; private set; } = null!;
    public UiContext Ui { get; private set; } = null!;
    public TagEdits Edits { get; private set; } = null!;
    public TagPanelViewModel Panel { get; private set; } = null!;
    public List<EditDone> Done { get; } = [];

    /// <param name="toasts">The toast service the edits talk to instead of <see cref="Toasts"/>.</param>
    public static async Task<TagFixture> OpenAsync(int files, long undoBytes = 64L << 20, IToastService? toasts = null)
    {
        var f = new TagFixture();
        f.Host = await f._f.OpenAsync(create: true);
        if (files > 0) await SeedAsync(f.Host, files);
        f.Files = [.. f.Query("SELECT id FROM files ORDER BY id").Select(long.Parse)];
        f.Ui = new UiContext(AvaloniaUiDispatcher.Instance, f.Dialogs, toasts ?? f.Toasts, new AppSettingsStore(Path.Combine(f._f.Tmp.Path, "s.json")));
        f.Undo = new UndoHistory(maxBytes: undoBytes);
        f.Edits = new TagEdits(f.Host, f.Ui, f.Undo);
        f.Edits.Done += f.Done.Add;
        f.Panel = new TagPanelViewModel(f.Host, f.Ui, f.Edits);
        return f;
    }

    public static TagRequest Tag(string name, string group = "") => new(new TagRef(group, name), name);

    /// <summary>Gives the tags to the files through the service, as an earlier session would have.</summary>
    public async Task GiveAsync(IReadOnlyList<long> files, params TagRequest[] tags) =>
        await Host.Tags.AddAsync(files, tags, null, TestContext.Current.CancellationToken);

    public Task<long> EnsureAsync(string name, string group = "") => Host.Tags.EnsureTagAsync(Tag(name, group), TestContext.Current.CancellationToken);

    public long Id(string name) => long.Parse(Assert.Single(Query($"SELECT id FROM tags WHERE name = '{name}'")));

    public async Task ShowAsync(params long[] files)
    {
        Panel.Show(files, false);
        await SettleAsync();
    }

    /// <summary>Waits until the panel read what it was asked and nothing is left in the dispatcher's queue.</summary>
    public async Task SettleAsync()
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await PumpAsync(() => Panel.Idle.IsCompleted && !Edits.IsWorking);
        }
    }

    public async Task PumpAsync(Func<bool> condition, string what = "condition")
    {
        var start = Environment.TickCount64;
        while (true)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) break;
            Assert.True(Environment.TickCount64 - start < 30_000, "timed out waiting for " + what);
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Dispatcher.UIThread.RunJobs();
    }

    public IReadOnlyList<TagPanelItem> Items => [.. Panel.Groups.SelectMany(g => g.Tags)];

    public TagPanelItem Item(string name) => Items.Single(i => i.Row.Name == name);

    /// <summary>"sky 3 | from rules" per row, headings as "[general]".</summary>
    public IReadOnlyList<string> Lines() =>
    [
        .. Panel.Entries.Select(e => e switch
        {
            TagPanelHeader h => $"[{h.Title}]",
            TagPanelItem i => $"{i.Row.Name} {i.Row.CountText}{(i.Row.Note is { } note ? " | " + note : "")}",
            _ => "?",
        }),
    ];

    public void Sql(string sql) => Host.Session.Db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd.ExecuteNonQuery();
    }).GetAwaiter().GetResult();

    public List<string> Query(string sql)
    {
        using var c = Host.Session.Db.OpenReader();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var rows = new List<string>();
        while (r.Read()) rows.Add(r.IsDBNull(0) ? "-" : r.GetValue(0).ToString()!);
        return rows;
    }

    public async ValueTask DisposeAsync()
    {
        var closing = Task.WhenAll(Panel.CloseAsync(), Edits.CloseAsync(), Undo.CloseAsync());
        await PumpAsync(() => closing.IsCompleted, "closing");
        await closing;
        await Host.DisposeAsync();
        _f.Dispose();
    }
}
