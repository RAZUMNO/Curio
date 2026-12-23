using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Curio.App.Services;
using Curio.Core.Hashing;
using Curio.App.ViewModels;
using Curio.Core.Search;

namespace Curio.App.Tests;

/// <summary>One stream the test feeds chunk by chunk.</summary>
internal sealed class FakeStream(SearchRequest request)
{
    private readonly Channel<long[]> _chunks = Channel.CreateUnbounded<long[]>();

    public SearchRequest Request { get; } = request;

    public CancellationToken Token { get; set; }

    /// <summary>Completes when the reader left the stream, however it left it.</summary>
    public TaskCompletionSource Left { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Send(params long[] ids) => _chunks.Writer.TryWrite(ids);

    public void Finish() => _chunks.Writer.TryComplete();

    public void Fail(Exception e) => _chunks.Writer.TryComplete(e);

    public async IAsyncEnumerable<long[]> ReadAsync([EnumeratorCancellation] CancellationToken ct)
    {
        try
        {
            await foreach (var chunk in _chunks.Reader.ReadAllAsync(ct)) yield return chunk;
        }
        finally
        {
            Left.TrySetResult();
        }
    }
}

/// <summary>A search engine whose streams the test controls.</summary>
internal sealed class FakeSearchEngine : ISearchEngine
{
    private readonly Channel<FakeStream> _streams = Channel.CreateUnbounded<FakeStream>();

    public IReadOnlyList<DeletedHashNotice> Notices { get; set; } = [];

    /// <summary>How many streams searches opened.</summary>
    public int Opened { get; private set; }

    /// <summary>The next stream a search opened.</summary>
    public async Task<FakeStream> NextAsync() => await _streams.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(30));

    public IAsyncEnumerable<long[]> StreamIdsAsync(SearchRequest request, CancellationToken ct)
    {
        var stream = new FakeStream(request) { Token = ct };
        _streams.Writer.TryWrite(stream);
        Opened++;
        return stream.ReadAsync(ct);
    }

    public Task<IReadOnlyList<DeletedHashNotice>> DeletedHashesAsync(SearchNode? query, CancellationToken ct) => Task.FromResult(Notices);
}

/// <summary>A delay the test ends by hand.</summary>
internal sealed class ManualDelay
{
    public List<(TimeSpan Span, TaskCompletionSource Done, CancellationToken Token)> Calls { get; } = [];

    public Task Delay(TimeSpan span, CancellationToken ct)
    {
        var done = new TaskCompletionSource();
        ct.Register(() => done.TrySetCanceled(ct));
        Calls.Add((span, done, ct));
        return done.Task;
    }

    public void Fire()
    {
        foreach (var call in Calls.ToList()) call.Done.TrySetResult();
    }
}

internal static class SearchTestSupport
{
    public static SearchRequest Everything { get; } = new(new AndNode([]), LibraryView.All, SortOrder.Default);

    public static UiContext Ui(IUiDispatcher dispatcher, string settingsFolder) =>
        new(dispatcher, new FakeDialogService(), new FakeToastService(), new AppSettingsStore(Path.Combine(settingsFolder, "settings.json")));

    public static async Task UntilAsync(Func<bool> condition, string what = "condition")
    {
        var start = Environment.TickCount64;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 - start < 30_000, "timed out waiting for " + what);
            await Task.Delay(5);
        }
    }

    /// <summary>
    /// Inserts <paramref name="count"/> image files straight into the library database, newest last, and an empty file where
    /// each row says its file is (a trash or restore asks for it).
    /// </summary>
    public static async Task SeedAsync(LibraryHost host, int count, string status = "inbox")
    {
        await InsertAsync(host, count, status);
        WriteFiles(host);
    }

    private static void WriteFiles(LibraryHost host)
    {
        var layout = host.Session.Layout;
        using var c = host.Session.Db.OpenReader();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT sha256, ext, status FROM files";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var sha = Hash256.FromBytes((byte[])r.GetValue(0));
            var path = r.GetString(2) == "trashed" ? layout.TrashPath(sha, r.GetString(1)) : layout.StoredPath(sha, r.GetString(1));
            if (File.Exists(path)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
        }
    }

    private static Task InsertAsync(LibraryHost host, int count, string status) =>
        host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < $count)
                INSERT INTO files(sha256, storage, ext, md5, size, mime, width, height, status, imported_at, modified_at, disk_mtime)
                SELECT randomblob(32), 'store', 'png', randomblob(16), 1000, 'image/png', 100, 100, $status, i, i, i FROM n
                """;
            cmd.Parameters.AddWithValue("$count", count);
            cmd.Parameters.AddWithValue("$status", status);
            return cmd.ExecuteNonQuery();
        });
}
