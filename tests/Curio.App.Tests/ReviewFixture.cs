using System.Security.Cryptography;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Data.Repositories;
using Curio.Media.Imaging;
using NetVips;

namespace Curio.App.Tests;

/// <summary>A temp library with held Import review items made by the real pipeline.</summary>
internal sealed class ReviewFixture : IAsyncDisposable
{
    private readonly HostFixture _fixture = new();
    private readonly List<ImportReviewViewModel> _panels = [];
    private string _src = "";

    public LibraryHost Host { get; private set; } = null!;

    public FakeToastService Toasts { get; } = new();

    public UiContext Ui { get; private set; } = null!;

    public static async Task<ReviewFixture> CreateAsync()
    {
        var f = new ReviewFixture();
        f.Host = await f._fixture.OpenAsync(create: true);
        f._src = Path.Combine(f._fixture.Tmp.Path, "in");
        Directory.CreateDirectory(f._src);
        f.Ui = new UiContext(AvaloniaUiDispatcher.Instance, new FakeDialogService(), f.Toasts,
            new AppSettingsStore(Path.Combine(f._fixture.Tmp.Path, "settings.json")));
        return f;
    }

    public string Src(string name) => Path.Combine(_src, name);

    public async Task<ImportOutcome> ImportAsync(string path, string? arrivalName = null) =>
        await Host.Pipeline.ImportAsync(new ImportRequest(path, arrivalName ?? Path.GetFileName(path), false), TestContext.Current.CancellationToken);

    /// <summary>A grey noise picture: different seeds are not look-alikes.</summary>
    public static Image Photo(int w, int h, int seed)
    {
        VipsSetup.EnsureInitialized();
        using var noise = Image.Gaussnoise(w, h, sigma: 3000, mean: 128, seed: seed);
        using var blurred = noise.Gaussblur(12);
        using var grey = blurred.Cast(Enums.BandFormat.Uchar);
        using var rgb = grey.Bandjoin(grey, grey);
        return rgb.Copy(interpretation: Enums.Interpretation.Srgb);
    }

    public string Write(string name, int seed)
    {
        using var img = Photo(400, 300, seed);
        img.WriteToFile(Src(name));
        return Src(name);
    }

    /// <summary>A stored file and its half-size JPEG held as a near match.</summary>
    public async Task<ImportOutcome> NearMatchAsync(string name = "small.jpg", int seed = 11)
    {
        using var img = Photo(400, 300, seed);
        img.WriteToFile(Src($"orig{seed}.png"));
        Assert.Equal(ImportOutcomeKind.Imported, (await ImportAsync(Src($"orig{seed}.png"))).Kind);
        using (var half = img.Resize(0.5)) half.Jpegsave(Src(name), q: 75);
        var held = await ImportAsync(Src(name));
        Assert.Equal((ImportOutcomeKind.HeldForReview, ImportReasons.NearMatch), (held.Kind, held.Reason));
        return held;
    }

    /// <summary>A file remembered as deleted, arriving again.</summary>
    public async Task<ImportOutcome> PreviouslyDeletedAsync(string name = "gone.png", int seed = 21)
    {
        var path = Write(name, seed);
        var sha = SHA256.HashData(await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        await Host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, sha, KnownHashStatus.Deleted, null, null, null, true), 1);
            return 0;
        }, TestContext.Current.CancellationToken);
        var held = await ImportAsync(path);
        Assert.Equal((ImportOutcomeKind.HeldForReview, ImportReasons.PreviouslyDeleted), (held.Kind, held.Reason));
        return held;
    }

    /// <summary>A stored file moved to the Trash, then imported again. Returns the trashed file's id.</summary>
    public async Task<long> InTrashAsync(string name = "binned.png", int seed = 31)
    {
        var path = Write(name, seed);
        var first = await ImportAsync(path);
        Assert.Equal(ImportOutcomeKind.Imported, first.Kind);
        await Host.Trash.TrashAsync(first.FileId!.Value);
        var held = await ImportAsync(path);
        Assert.Equal((ImportOutcomeKind.HeldForReview, ImportReasons.InTrash), (held.Kind, held.Reason));
        return first.FileId.Value;
    }

    public async Task<ImportReviewViewModel> PanelAsync()
    {
        var panel = new ImportReviewViewModel(Host, Ui);
        _panels.Add(panel);
        await panel.RefreshAsync();
        return panel;
    }

    public List<string> Rows(string sql)
    {
        using var c = Host.Session.Db.OpenReader();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var rows = new List<string>();
        while (r.Read()) rows.Add(Convert.ToString(r.GetValue(0), System.Globalization.CultureInfo.InvariantCulture)!);
        return rows;
    }

    public string Staged(string name) => Path.Combine(Host.Session.Layout.StagingDir, name);

    public int StagedFiles => Directory.GetFiles(Host.Session.Layout.StagingDir).Length;

    public async ValueTask DisposeAsync()
    {
        foreach (var panel in _panels) await panel.CloseAsync();
        await Host.DisposeAsync();
        _fixture.Dispose();
    }
}
