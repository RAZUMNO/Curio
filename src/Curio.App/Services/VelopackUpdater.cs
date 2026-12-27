using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using Curio.Core.Updates;
using Curio.Online.Updates;
using Velopack;
using Velopack.Exceptions;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;

namespace Curio.App.Services;

/// <summary>
/// The installed Curio, through Velopack (MU spec §7, §11). Velopack moves the package into place and starts the update
/// program; what may be installed is decided here, by our signed list of versions, which is kept beside the package.
/// Only files in <c>packages</c> are ever deleted, under names built from a version number.
/// </summary>
public sealed class VelopackUpdater(
    ReleaseFeed feed, IReadOnlyList<string> keys, IVelopackLocator? locator = null, CurioProcesses? processes = null)
    : IAppUpdater
{
    private const string ListName = "signed-list.json";
    private const string SignatureName = ListName + ".sig";
    private const string Temporary = ".tmp";
    private const int MaxListBytes = 64 * 1024;
    private const int MaxSignatureBytes = 1024;

    private readonly IVelopackLocator _locator = locator ?? VelopackLocator.Current;
    private readonly CurioProcesses _processes = processes ?? CurioProcesses.OfThisPc();

    public bool IsInstalled => Here() is not null;

    public string? ProgramFolder => Here()?.Folder;

    // Task.Run: files are read, hashed and deleted, which the UI thread must not wait for.
    public Task<ReadyUpdate?> ReadyAsync(CancellationToken ct) => Task.Run(() => CheckAsync(ct), ct);

    public Task<ReleaseOffer?> FindAsync(bool tests, CancellationToken ct) =>
        IsInstalled ? Task.Run(() => feed.FindAsync(tests, ct), ct) : Task.FromResult<ReleaseOffer?>(null);

    public Task<ReadyUpdate> DownloadAsync(ReleaseOffer offer, IProgress<int>? progress, CancellationToken ct) =>
        Task.Run(() => FetchAsync(offer, progress, ct), ct);

    public Task DiscardAsync() => Task.Run(() =>
    {
        if (Here() is not { } here) return;
        try
        {
            // The list first: without it nothing counts.
            DeleteList(here);
            DeleteNewer(here, keep: null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw UpdateException.OfFile(e);
        }
    });

    public async Task InstallAsync(ReadyUpdate update, bool restart)
    {
        if (!IsInstalled) throw new UpdateException(UpdateProblem.NotInstalled);
        if (await ReadyAsync(CancellationToken.None).ConfigureAwait(false) != update) throw new UpdateException(UpdateProblem.Damaged);

        var manager = new UpdateManager(
            new Source((_, _, _) => throw new NotSupportedException()), options: null, _locator);
        try
        {
            manager.WaitExitThenApplyUpdates(Asset(update.Version), silent: false, restart, restartArgs: null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            // Update.exe is gone, or something does not let it start.
            throw new UpdateException(UpdateProblem.NotInstalled, e);
        }
    }

    public bool OtherCopyRuns() => Here() is { } here && _processes.OtherCopyRuns(here.Folder);

    public bool UpdateRuns() => Here() is { } here && _processes.UpdateRuns(here.Folder);

    private Installation? Here() =>
        _locator.CurrentlyInstalledVersion is { } version && _locator.AppId is not null
        && _locator.RootAppDir is { } folder && _locator.PackagesDir is { } packages
            ? new Installation(folder, packages, new Version(version.Major, version.Minor, version.Patch))
            : null;

    private async Task<ReadyUpdate?> CheckAsync(CancellationToken ct)
    {
        if (Here() is not { } here) return null;
        try
        {
            var list = await ReadListAsync(here, ct);
            if (list is not null
                && (list.Version <= here.Version || !await FitsAsync(here.File(list.FileName), list, ct)))
            {
                list = null;
            }

            if (list is null) DeleteList(here);
            DeleteNewer(here, keep: list?.FileName);
            return list is null ? null : new ReadyUpdate(list.Version, list.Sha256);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Held by another program, for one: that says nothing about the package, so it stays.
            throw UpdateException.OfFile(e);
        }
    }

    // Null when the two files are not there or are not a list of ours.
    private async Task<SignedList?> ReadListAsync(Installation here, CancellationToken ct)
    {
        var list = await ReadAtMostAsync(here.File(ListName), MaxListBytes, ct);
        var signature = await ReadAtMostAsync(here.File(SignatureName), MaxSignatureBytes, ct);
        if (list is null || signature is null) return null;
        try
        {
            return SignedList.Read(list, Encoding.ASCII.GetString(signature), keys);
        }
        catch (UpdateException)
        {
            return null;
        }
    }

    private static async Task<byte[]?> ReadAtMostAsync(string file, int limit, CancellationToken ct)
    {
        try
        {
            await using var from = File.OpenRead(file);
            var bytes = new byte[limit + 1];
            var length = await from.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, ct);
            return length <= limit ? bytes[..length] : null;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static async Task<bool> FitsAsync(string package, SignedList list, CancellationToken ct)
    {
        var file = new FileInfo(package);
        if (!file.Exists || file.Length != list.Size) return false;

        await using var from = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read, 0, useAsync: true);
        return Convert.ToHexString(await SHA256.HashDataAsync(from, ct)) == list.Sha256;
    }

    private async Task<ReadyUpdate> FetchAsync(ReleaseOffer offer, IProgress<int>? progress, CancellationToken ct)
    {
        if (Here() is not { } here) throw new UpdateException(UpdateProblem.NotInstalled);

        // Anybody can make a SignedList: only what the signature says is used, the file's name above all.
        var list = SignedList.Read(offer.List.Bytes, offer.List.Signature, keys);
        if (list.Version <= here.Version) throw new UpdateException(UpdateProblem.Unreadable);

        var package = here.File(list.FileName);
        try
        {
            // Velopack takes a file that is there for a good one.
            if (File.Exists(package) && !await FitsAsync(package, list, ct)) File.Delete(package);

            var source = new Source((file, percent, cancel) =>
                feed.DownloadAsync(offer with { List = list }, file, new Percent(percent), cancel));
            var asset = Asset(list.Version);
            asset.Size = list.Size;
            asset.SHA256 = list.Sha256;
            await new UpdateManager(source, options: null, _locator).DownloadUpdatesAsync(
                new UpdateInfo(asset, isDowngrade: false), p => progress?.Report(p), ct);
        }
        catch (ChecksumFailedException e)
        {
            throw new UpdateException(UpdateProblem.Damaged, e);
        }
        catch (AcquireLockFailedException e)
        {
            throw new UpdateException(UpdateProblem.Disk, e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw UpdateException.OfFile(e);
        }

        try
        {
            // The list last: with it the package counts.
            Write(here.File(SignatureName), Encoding.ASCII.GetBytes(list.Signature));
            Write(here.File(ListName), list.Bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Without them the package is of no use, and it takes room on a disk that may be full.
            DeleteList(here);
            Delete(package);
            throw UpdateException.OfFile(e);
        }

        return new ReadyUpdate(list.Version, list.Sha256);
    }

    private static void Write(string file, byte[] bytes)
    {
        var temporary = file + Temporary;
        using (var to = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            to.Write(bytes);
            to.Flush(flushToDisk: true);
        }

        File.Move(temporary, file, overwrite: true);
    }

    private static void DeleteList(Installation here)
    {
        foreach (var name in (string[])[ListName, SignatureName])
        {
            Delete(here.File(name));
            Delete(here.File(name + Temporary));
        }
    }

    // Packages of versions above ours, and only files named as ours are.
    private static void DeleteNewer(Installation here, string? keep)
    {
        if (!Directory.Exists(here.Packages)) return;

        foreach (var file in Directory.GetFiles(here.Packages))
        {
            var name = Path.GetFileName(file);
            if (name != keep && name.Split('-') is [_, var number, _] && ReleaseVersion.Parse(number) is { } version
                && name == SignedList.PackageName(version) && version > here.Version)
            {
                Delete(file);
            }
        }
    }

    private static void Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Held by another program. It is checked again before it counts.
        }
    }

    private static VelopackAsset Asset(Version version) => new()
    {
        PackageId = SignedList.PackageId,
        Version = new SemanticVersion(version.Major, version.Minor, version.Build),
        Type = VelopackAssetType.Full,
        FileName = SignedList.PackageName(version),
    };

    private sealed record Installation(string Folder, string Packages, Version Version)
    {
        public string File(string name) => Path.Combine(Packages, name);
    }

    private sealed class Percent(Action<int> tell) : IProgress<int>
    {
        public void Report(int value) => tell(value);
    }

    // Velopack's way to the package. It has no list to give: only ReleaseFeed asks the network what there is.
    private sealed class Source(Func<string, Action<int>, CancellationToken, Task> download) : IUpdateSource
    {
        public Task<VelopackAssetFeed> GetReleaseFeed(
            IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, VelopackAsset? latestLocalRelease = null) =>
            Task.FromResult(new VelopackAssetFeed { Assets = [] });

        public Task DownloadReleaseEntry(
            IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> progress,
            CancellationToken cancelToken = default) => download(localFile, progress, cancelToken);
    }
}
