using System.Threading.Channels;
using Curio.App.Services;
using Curio.Online.Updates;

namespace Curio.App.Tests;

/// <summary>
/// An installed Curio without files or network. <see cref="OnDisk"/> is what is downloaded and good. It counts the calls,
/// and notes two that ran at once, which the real updater does not allow.
/// </summary>
internal sealed class FakeUpdater : IAppUpdater
{
    private int _running;

    public bool IsInstalled { get; set; } = true;

    public string? ProgramFolder => IsInstalled ? "program" : null;

    public ReadyUpdate? OnDisk { get; set; }

    public bool HasSignedList => OnDisk is not null;

    /// <summary>What asking for the running processes of the update program throws.</summary>
    public Exception? UpdateRunsFails { get; set; }

    public ReleaseOffer? Offered { get; set; }

    /// <summary>What a test version offers on top, for copies that ask for them.</summary>
    public ReleaseOffer? OfferedToTesters { get; set; }

    /// <summary>What GitHub says about the running version; null when its release is not listed.</summary>
    public bool? InstalledIsTest { get; set; }

    public List<bool?> Finds { get; } = [];

    /// <summary>What Curio knew about the running version, find by find.</summary>
    public List<bool> Known { get; } = [];
    public int Downloads { get; private set; }
    public int Discards { get; private set; }
    public int Asked { get; private set; }
    public List<(ReadyUpdate Update, bool Restart)> Installed { get; } = [];
    public bool Overlapped { get; private set; }

    public Exception? ReadyFails { get; set; }
    public Exception? FindFails { get; set; }
    public Exception? DownloadFails { get; set; }
    public Exception? InstallFails { get; set; }

    /// <summary>When set, a find or a download waits for it (a cancel ends the wait, unless it is deaf).</summary>
    public TaskCompletionSource? FindGate { get; set; }

    public TaskCompletionSource? DownloadGate { get; set; }

    /// <summary>A download or an install that does not come back on a cancel.</summary>
    public bool Deaf { get; set; }

    /// <summary>When set, the next question about the disk waits for it and does not listen to the cancel.</summary>
    public TaskCompletionSource? ReadyGate { get; set; }

    /// <summary>Completes when a question about the disk has begun.</summary>
    public TaskCompletionSource Asking { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>When set, an install waits for it.</summary>
    public TaskCompletionSource? InstallGate { get; set; }

    /// <summary>Runs at the moment the update program would be started.</summary>
    public Action? Installing { get; set; }

    /// <summary>Completes when an install has begun.</summary>
    public TaskCompletionSource InstallBegun { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes when a find has begun.</summary>
    public TaskCompletionSource Finding { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes when a download has begun.</summary>
    public TaskCompletionSource Downloading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IProgress<int>? Progress { get; private set; }

    public bool OtherCopy { get; set; }

    public Queue<bool> UpdateRunsAnswers { get; } = new();

    /// <summary>The update program runs until this is false again.</summary>
    public bool UpdateRunning { get; set; }

    public static ReleaseOffer Offer(Version version, char hash = 'A', bool test = false) =>
        new(new SignedList(version, "package", 1, new string(hash, 64), [], ""), new Uri("https://example.invalid/package"), test);

    public static ReadyUpdate Ready(Version version, char hash = 'A') => new(version, new string(hash, 64));

    public Task<ReadyUpdate?> ReadyAsync(CancellationToken ct) => Alone(async () =>
    {
        Asked++;
        Asking.TrySetResult();
        if (ReadyGate is { } gate) await gate.Task;
        if (ReadyFails is { } e) throw e;
        return OnDisk;
    });

    public async Task<ReleaseAnswer> FindAsync(bool? tests, bool knownTest, CancellationToken ct)
    {
        Finds.Add(tests);
        Known.Add(knownTest);
        Finding.TrySetResult();
        if (FindGate is { } gate) await gate.Task.WaitAsync(ct);
        if (FindFails is { } e) throw e;
        // As the real one: nobody chose means the finished version, and a test version only while there is none.
        var offer = tests switch
        {
            true => OfferedToTesters ?? Offered,
            false => Offered,
            null => Offered ?? (InstalledIsTest ?? knownTest ? OfferedToTesters : null),
        };
        return new ReleaseAnswer(offer, InstalledIsTest);
    }

    public Task<ReadyUpdate> DownloadAsync(ReleaseOffer offer, IProgress<int>? progress, CancellationToken ct) => Alone(async () =>
    {
        Downloads++;
        Progress = progress;
        Downloading.TrySetResult();
        if (DownloadGate is { } gate) await gate.Task.WaitAsync(Deaf ? CancellationToken.None : ct);
        if (DownloadFails is { } e) throw e;
        return OnDisk = new ReadyUpdate(offer.List.Version, offer.List.Sha256);
    });

    public Task DiscardAsync() => Alone(() =>
    {
        Discards++;
        OnDisk = null;
        return Task.FromResult(true);
    });

    public Task InstallAsync(ReadyUpdate update, bool restart, CancellationToken ct) => Alone(async () =>
    {
        InstallBegun.TrySetResult();
        Installing?.Invoke();
        if (InstallGate is { } gate) await gate.Task.WaitAsync(Deaf ? CancellationToken.None : ct);
        // Directly before the start, as the real one.
        ct.ThrowIfCancellationRequested();
        if (InstallFails is { } e) throw e;
        Installed.Add((update, restart));
        return true;
    });

    public bool OtherCopyRuns() => OtherCopy;

    public bool UpdateRuns() => UpdateRunsFails is { } e ? throw e : UpdateRunning || UpdateRunsAnswers.TryDequeue(out var runs) && runs;

    private async Task<T> Alone<T>(Func<Task<T>> call)
    {
        if (Interlocked.Increment(ref _running) > 1) Overlapped = true;
        try
        {
            return await call();
        }
        finally
        {
            Interlocked.Decrement(ref _running);
        }
    }
}

/// <summary>Waits that the test ends by hand.</summary>
internal sealed class HandDelay
{
    private readonly Channel<(TimeSpan Span, TaskCompletionSource End)> _asked =
        Channel.CreateUnbounded<(TimeSpan, TaskCompletionSource)>();

    public Task Delay(TimeSpan span, CancellationToken ct)
    {
        var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ct.Register(() => end.TrySetCanceled(ct));
        _asked.Writer.TryWrite((span, end));
        return end.Task;
    }

    /// <summary>A wait was asked for that nobody has taken.</summary>
    public bool AskedAgain => _asked.Reader.TryPeek(out _);

    /// <summary>The next wait that was asked for. A time limit, so that a wait that never comes fails and does not hang.</summary>
    public async Task<(TimeSpan Span, TaskCompletionSource End)> NextAsync() =>
        await _asked.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(20));
}
