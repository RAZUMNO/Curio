using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Curio.Online.Updates;

namespace Curio.Online.Tests;

/// <summary>GitHub without a network: answers by address, and remembers what was asked.</summary>
internal sealed class FakeGitHub : HttpMessageHandler
{
    public const string Api = "https://api.github.com/repos/RAZUMNO/Curio/releases?per_page=30";

    private readonly Dictionary<string, Func<HttpResponseMessage>> _answers = [];

    public List<(string Address, Dictionary<string, string> Headers)> Requests { get; } = [];

    public static string Download(string version, string name) =>
        $"https://github.com/RAZUMNO/Curio/releases/download/v{version}/{name}";

    public static string PackageName(string version) => $"CurioApp-{version}-full.nupkg";

    public void Answer(string address, Func<HttpResponseMessage> answer) => _answers[address] = answer;

    public void Answer(string address, byte[] body) =>
        Answer(address, () => new HttpResponseMessage { Content = new ByteArrayContent(body) });

    public void Answer(string address, string body) => Answer(address, Encoding.UTF8.GetBytes(body));

    public void Releases(params JsonNode[] releases) => Answer(Api, new JsonArray(releases).ToJsonString());

    /// <summary>One release as GitHub tells of it; without names, it has all the files a Windows copy needs.</summary>
    public static JsonObject Release(string version, bool draft = false, bool prerelease = false, params string[] names)
    {
        if (names.Length == 0) names = ["releases.win.json", "releases.win.json.sig", PackageName(version)];
        return new JsonObject
        {
            ["tag_name"] = "v" + version,
            ["draft"] = draft,
            ["prerelease"] = prerelease,
            ["assets"] = new JsonArray([.. names.Select(name => (JsonNode)new JsonObject
            {
                ["name"] = name,
                ["browser_download_url"] = Download(version, name),
            })]),
        };
    }

    /// <summary>The files of a release: the list, its signature and the package.</summary>
    public void Publish(string version, TestKey key, byte[] package, string? listed = null)
    {
        var list = Encoding.UTF8.GetBytes(
            $$"""{"Assets":[{"PackageId":"CurioApp","Version":"{{listed ?? version}}","Type":"Full","FileName":"{{PackageName(listed ?? version)}}","SHA256":"{{Convert.ToHexString(SHA256.HashData(package))}}","Size":{{package.Length}}}]}""");
        Answer(Download(version, "releases.win.json"), list);
        Answer(Download(version, "releases.win.json.sig"), key.Sign(list));
        Answer(Download(version, PackageName(version)), package);
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var address = request.RequestUri!.AbsoluteUri;
        Requests.Add((address, request.Headers.ToDictionary(h => h.Key, h => string.Join(" ", h.Value))));

        var response = _answers.TryGetValue(address, out var answer) ? answer() : new HttpResponseMessage(HttpStatusCode.NotFound);
        response.RequestMessage = request;
        return Task.FromResult(response);
    }
}

/// <summary>A body without a length that gives what it has, then either ends, goes on for ever or stands still.</summary>
internal sealed class SlowBody(byte[] first, SlowBody.Then then) : Stream
{
    internal enum Then
    {
        Endless,
        Still,
    }

    private readonly TaskCompletionSource _still = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public long Given { get; private set; }

    /// <summary>Done when the reader waits for a byte that will not come.</summary>
    public Task StandsStill => _still.Task;

    public static HttpResponseMessage Response(Stream body) => new() { Content = new StreamContent(body) };

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var count = Given < first.Length ? (int)Math.Min(buffer.Length, first.Length - Given)
            : then == Then.Endless ? buffer.Length
            : 0;
        if (count == 0)
        {
            _still.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        if (Given < first.Length) first.AsSpan((int)Given, count).CopyTo(buffer.Span);
        Given += count;
        return count;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>Time that passes only when the test says so.</summary>
internal sealed class FakeTime : TimeProvider
{
    private readonly Lock _gate = new();
    private readonly List<Timer> _timers = [];
    private TimeSpan _now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new Timer(this, () => callback(state));
        lock (_gate) _timers.Add(timer);
        timer.Change(dueTime, period);
        return timer;
    }

    public void Advance(TimeSpan by)
    {
        Timer[] due;
        lock (_gate)
        {
            _now += by;
            due = [.. _timers.Where(t => t.Due <= _now)];
            foreach (var timer in due) timer.Due = null;
        }

        foreach (var timer in due) timer.Fire();
    }

    private sealed class Timer(FakeTime time, Action fire) : ITimer
    {
        public TimeSpan? Due { get; set; }

        public void Fire() => fire();

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (time._gate) Due = dueTime == Timeout.InfiniteTimeSpan ? null : time._now + dueTime;
            return true;
        }

        public void Dispose()
        {
            lock (time._gate) time._timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
