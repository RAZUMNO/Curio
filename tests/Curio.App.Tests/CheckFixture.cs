using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Import;
using Curio.Data.Sql;

namespace Curio.App.Tests;

/// <summary>A temp library with imported pictures, for damaging and checking.</summary>
internal sealed class CheckFixture : IAsyncDisposable
{
    private readonly HostFixture _fixture = new();
    private readonly List<LibraryCheckViewModel> _panels = [];

    public LibraryHost Host { get; private set; } = null!;

    public FakeToastService Toasts { get; } = new();

    public UiContext Ui { get; private set; } = null!;

    public static async Task<CheckFixture> CreateAsync(HostOptions? options = null)
    {
        var f = new CheckFixture();
        f.Host = await f._fixture.OpenAsync(create: true, options is null ? null : options with { Ffmpeg = f._fixture.NoFfmpeg() });
        Directory.CreateDirectory(Path.Combine(f._fixture.Tmp.Path, "in"));
        f.Ui = new UiContext(ImmediateUiDispatcher.Instance, new FakeDialogService(), f.Toasts,
            new AppSettingsStore(Path.Combine(f._fixture.Tmp.Path, "settings.json")));
        return f;
    }

    public string Tmp => _fixture.Tmp.Path;

    /// <summary>Imports a picture and returns where the library stored it.</summary>
    public async Task<string> ImportAsync(string name, int seed)
    {
        var path = Path.Combine(_fixture.Tmp.Path, "in", name);
        using (var img = ReviewFixture.Photo(400, 300, seed)) img.WriteToFile(path);
        var outcome = await Host.Pipeline.ImportAsync(new ImportRequest(path, name, false), TestContext.Current.CancellationToken);
        Assert.Equal(ImportOutcomeKind.Imported, outcome.Kind);
        var sha = Curio.Core.Hashing.Hash256.FromBytes(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken)));
        return Host.Session.Layout.StoredPath(sha, "png");
    }

    public Task SqlAsync(string sql) => Host.Session.Db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd.ExecuteNonQuery();
    }, TestContext.Current.CancellationToken);

    public async Task<LibraryCheckViewModel> PanelAsync(UiContext? ui = null)
    {
        var panel = new LibraryCheckViewModel(Host, ui ?? Ui);
        _panels.Add(panel);
        await panel.RefreshAsync();
        return panel;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var panel in _panels) await panel.CloseAsync();
        await Host.DisposeAsync();
        _fixture.Dispose();
    }
}
