using Curio.Online.Updates;

namespace Curio.App.Services;

/// <summary>A newer version that is downloaded, signed and checked.</summary>
public sealed record ReadyUpdate(Version Version, string Sha256);

/// <summary>
/// Everything about the installed program and its updates (MU spec §7, §11). Every way it can fail is an
/// <see cref="UpdateException"/>, except the caller's own cancel. Not for two of these calls at once: the one who uses it
/// makes them one after the other. What reads or changes the download fails with <see cref="UpdateProblem.InUse"/> while
/// another window does.
/// </summary>
public interface IAppUpdater
{
    bool IsInstalled { get; }

    /// <summary>The folder Curio is installed in (…\CurioApp); null when this copy was not installed.</summary>
    string? ProgramFolder { get; }

    /// <summary>
    /// The signed list of a download lies there, so there may be something to install. One look at a file, without a
    /// check of anything: the UI thread may ask.
    /// </summary>
    bool HasSignedList { get; }

    /// <summary>What can be installed now: checked at this moment. What does not fit is deleted.</summary>
    Task<ReadyUpdate?> ReadyAsync(CancellationToken ct);

    /// <param name="tests">The user's choice about test versions; null when there is none.</param>
    /// <param name="knownTest">The running version was a test version when last seen.</param>
    Task<ReleaseAnswer> FindAsync(bool? tests, bool knownTest, CancellationToken ct);

    /// <summary>
    /// When this does not end well, what was ready before stays ready. One exception: when the last hand-over to Velopack,
    /// after a complete and checked download, fails, the older one is gone.
    /// </summary>
    Task<ReadyUpdate> DownloadAsync(ReleaseOffer offer, IProgress<int>? progress, CancellationToken ct);

    /// <summary>Deletes what was downloaded; throws when it is all still there afterwards.</summary>
    Task DiscardAsync();

    /// <summary>
    /// Checks once more, then starts the update program, which waits 60 seconds for this process to end: call it when
    /// nothing slow is left to do. The package is held open from the check on. Starts nothing while another Curio of
    /// this folder or the update program runs (<see cref="UpdateProblem.InUse"/>), or once <paramref name="ct"/> is
    /// cancelled, which is looked at last, directly before the start.
    /// </summary>
    Task InstallAsync(ReadyUpdate update, bool restart, CancellationToken ct);

    /// <summary>Another Curio from the same program folder runs.</summary>
    bool OtherCopyRuns();

    /// <summary>The update program of this program folder runs.</summary>
    bool UpdateRuns();
}

/// <summary>A copy that was not installed: it does nothing. Tests and tools get this.</summary>
public sealed class NoUpdater : IAppUpdater
{
    public bool IsInstalled => false;

    public string? ProgramFolder => null;

    public bool HasSignedList => false;

    public Task<ReadyUpdate?> ReadyAsync(CancellationToken ct) => Task.FromResult<ReadyUpdate?>(null);

    public Task<ReleaseAnswer> FindAsync(bool? tests, bool knownTest, CancellationToken ct) =>
        Task.FromResult(new ReleaseAnswer(null, null));

    public Task<ReadyUpdate> DownloadAsync(ReleaseOffer offer, IProgress<int>? progress, CancellationToken ct) =>
        Task.FromException<ReadyUpdate>(new UpdateException(UpdateProblem.NotInstalled));

    public Task DiscardAsync() => Task.CompletedTask;

    public Task InstallAsync(ReadyUpdate update, bool restart, CancellationToken ct) =>
        Task.FromException(new UpdateException(UpdateProblem.NotInstalled));

    public bool OtherCopyRuns() => false;

    public bool UpdateRuns() => false;
}
