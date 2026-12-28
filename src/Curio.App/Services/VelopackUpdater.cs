using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Curio.Core.Files;
using Curio.Core.Updates;
using Curio.Media.Files;
using Curio.Online.Updates;
using Velopack;
using Velopack.Exceptions;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;

namespace Curio.App.Services;

/// <summary>
/// The installed Curio, through Velopack (MU spec §7, §11). Velopack moves the package into place; what may be installed is
/// decided here, by our signed list of versions, which is kept beside the package. Only files in <c>packages</c> are ever
/// deleted, under our own fixed names and names built from a version number.
/// <para>Every window of Curio works in that one folder, so whoever reads or changes it holds <c>curio.lock</c> there.</para>
/// </summary>
public sealed class VelopackUpdater(
    ReleaseFeed feed, IReadOnlyList<string> keys, IVelopackLocator? locator = null, CurioProcesses? processes = null,
    IFreeSpace? disk = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    : IAppUpdater, IDisposable
{
    private const string ListName = "signed-list.json";
    private const string SignatureName = ListName + ".sig";
    private const string Temporary = ".tmp";

    // Never deleted: two windows would then each hold a file of their own.
    private const string LockName = "curio.lock";
    private const int LockAttempts = 5;
    private static readonly TimeSpan LockWait = TimeSpan.FromMilliseconds(250);

    // What is being downloaded. Velopack deletes files that end in .nupkg or .partial, and this is neither.
    private const string FetchName = "download" + Temporary;

    // Room beside the package and what the update program unpacks from it.
    private const long SpareBytes = 200 * 1024 * 1024;

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private readonly IFreeSpace _disk = disk ?? new FreeSpace();
    private readonly IVelopackLocator _locator = locator ?? VelopackLocator.Current;
    private readonly CurioProcesses _processes = processes ?? CurioProcesses.OfThisPc();

    // Open from the last check of the package until this process ends, so that nobody can change it meanwhile.
    private FileStream? _held;

    /// <summary>
    /// Closes the package that is held. Once an install was started, the app must not call this before the process ends:
    /// until then nobody may change what the update program is going to unpack.
    /// </summary>
    public void Dispose()
    {
        _held?.Dispose();
        _held = null;
    }

    public bool IsInstalled => Here() is not null;

    public string? ProgramFolder => InstalledFolder();

    public bool HasSignedList => Here() is { } here && File.Exists(here.File(ListName));

    // Task.Run: files are read, hashed and deleted, which the UI thread must not wait for.
    public Task<ReadyUpdate?> ReadyAsync(CancellationToken ct) => Task.Run(() => CheckAsync(ct), ct);

    public Task<ReleaseAnswer> FindAsync(bool? tests, bool knownTest, CancellationToken ct) =>
        IsInstalled
            ? Task.Run(() => feed.FindAsync(tests, knownTest, ct), ct)
            : Task.FromResult(new ReleaseAnswer(null, null));

    public Task<ReadyUpdate> DownloadAsync(ReleaseOffer offer, IProgress<int>? progress, CancellationToken ct) =>
        Task.Run(() => FetchAsync(offer, progress, ct), ct);

    public Task DiscardAsync() => Task.Run(async () =>
    {
        if (Here() is not { } here || !Directory.Exists(here.Packages)) return;
        using var folder = await LockAsync(here, CancellationToken.None);
        try
        {
            // The list first: without it nothing counts.
            DeleteList(here);
            Delete(here.File(FetchName));
            // With all three still there, a version that was withdrawn would be offered again.
            if (!DeleteNewer(here, keep: null) && File.Exists(here.File(ListName)) && File.Exists(here.File(SignatureName)))
            {
                throw new UpdateException(UpdateProblem.Disk);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw UpdateException.OfFile(e);
        }
    });

    public Task InstallAsync(ReadyUpdate update, bool restart, CancellationToken ct) => Task.Run(async () =>
    {
        if (Here() is not { } here) throw new UpdateException(UpdateProblem.NotInstalled);

        _held?.Dispose();
        _held = null;
        // Else the lock could not be made and it would read as a fault of the disk.
        if (!Directory.Exists(here.Packages)) throw new UpdateException(UpdateProblem.Damaged);
        // Until the update program runs; from then on UpdateRuns tells the other windows.
        using var folder = await LockAsync(here, ct);
        var package = await HoldAsync(here, update, ct);
        try
        {
            // Asked again this late: the check of the package takes a while, and an update stops every process of
            // the folder.
            if (OtherCopyRuns() || UpdateRuns()) throw new UpdateException(UpdateProblem.InUse);
            StartUpdate(here, package.Name, restart, ct);
        }
        catch
        {
            await package.DisposeAsync();
            throw;
        }

        _held = package;
    }, ct);

    public bool OtherCopyRuns() => Here() is { } here && _processes.OtherCopyRuns(here.Folder);

    public bool UpdateRuns() => Here() is { } here && _processes.UpdateRuns(here.Folder);

    // What uninstalling deletes, whether or not the copy can update itself.
    private string? InstalledFolder() =>
        _locator.CurrentlyInstalledVersion is not null && _locator.AppId == SignedList.PackageId ? _locator.RootAppDir : null;

    private Installation? Here() =>
        // Velopack takes a folder elsewhere when it cannot write into the program's: there nothing is ours to delete.
        InstalledFolder() is { } folder && _locator.CurrentlyInstalledVersion is { } version && _locator.PackagesDir is { } packages
        && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(packages)),
            Path.GetFullPath(Path.Combine(folder, "packages")), StringComparison.OrdinalIgnoreCase)
            ? new Installation(folder, packages, new Version(version.Major, version.Minor, version.Patch))
            : null;

    private async Task<ReadyUpdate?> CheckAsync(CancellationToken ct)
    {
        if (Here() is not { } here || !Directory.Exists(here.Packages)) return null;
        using var folder = await LockAsync(here, ct);
        try
        {
            // Left by a process that was killed while it downloaded.
            Delete(here.File(FetchName));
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

    // The folder for this window alone, until the answer is disposed.
    private async Task<FileStream> LockAsync(Installation here, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return new FileStream(here.File(LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION, and EWOULDBLOCK, which .NET on Linux puts in HResult as it is.
            catch (IOException e) when (e.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021) or 11)
            {
                if (attempt == LockAttempts) throw new UpdateException(UpdateProblem.InUse, e);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw UpdateException.OfFile(e);
            }

            await _delay(LockWait, ct);
        }
    }

    // Null when the two files are not there or are not a list of ours.
    private async Task<SignedList?> ReadListAsync(Installation here, CancellationToken ct)
    {
        var list = await ReadAtMostAsync(here.File(ListName), SignedList.MaxListBytes, ct);
        var signature = await ReadAtMostAsync(here.File(SignatureName), SignedList.MaxSignatureBytes, ct);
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

    // The package of what is ready, checked through the handle that is then kept.
    private async Task<FileStream> HoldAsync(Installation here, ReadyUpdate update, CancellationToken ct)
    {
        try
        {
            var list = await ReadListAsync(here, ct);
            if (list is null || list.Version <= here.Version || new ReadyUpdate(list.Version, list.Sha256) != update)
            {
                throw new UpdateException(UpdateProblem.Damaged);
            }

            var package = Open(here.File(list.FileName));
            var fits = false;
            try
            {
                fits = await FitsAsync(package, list, ct);
            }
            finally
            {
                if (!fits) await package.DisposeAsync();
            }

            return fits ? package : throw new UpdateException(UpdateProblem.Damaged);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new UpdateException(UpdateProblem.Damaged, e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw UpdateException.OfFile(e);
        }
    }

    // Not WaitExitThenApplyUpdates: it leaves --package out when the file is not there at that moment, and Update.exe then
    // picks the newest package by itself, which may be one that we never signed. The arguments are Velopack 1.2.161's.
    private void StartUpdate(Installation here, string package, bool restart, CancellationToken ct)
    {
        var process = _locator.Process;
        List<string> arguments =
        [
            "apply", "--package", package,
            "--waitPid", process.GetCurrentProcessId().ToString(CultureInfo.InvariantCulture),
        ];
        if (!restart) arguments.Add("--norestart");
        arguments.AddRange(["--rootDir", here.Folder, "--packageDir", here.Packages]);

        // Only Windows keeps a held file from being deleted.
        if (!File.Exists(package)) throw new UpdateException(UpdateProblem.Damaged);
        if (_locator.UpdateExePath is not { } program || !File.Exists(program))
        {
            throw new UpdateException(UpdateProblem.NotInstalled);
        }

        // The last moment at which nothing has been started.
        ct.ThrowIfCancellationRequested();
        try
        {
            process.StartProcess(program, arguments, Path.GetDirectoryName(program)!, showWindow: false);
        }
        catch (Exception e)
        {
            // Something does not let it start; Velopack throws a plain Exception when no process comes of it.
            throw new UpdateException(UpdateProblem.NotInstalled, e);
        }
    }

    private static FileStream Open(string file) =>
        new(file, FileMode.Open, FileAccess.Read, FileShare.Read, 0, useAsync: true);

    private static async Task<bool> FitsAsync(string package, SignedList list, CancellationToken ct)
    {
        if (!File.Exists(package)) return false;

        await using var from = Open(package);
        return await FitsAsync(from, list, ct);
    }

    private static async Task<bool> FitsAsync(FileStream from, SignedList list, CancellationToken ct) =>
        from.Length == list.Size && Convert.ToHexString(await SHA256.HashDataAsync(from, ct)) == list.Sha256;

    private async Task<ReadyUpdate> FetchAsync(ReleaseOffer offer, IProgress<int>? progress, CancellationToken ct)
    {
        if (Here() is not { } here) throw new UpdateException(UpdateProblem.NotInstalled);

        // Anybody can make a SignedList: only what the signature says is used, the file's name above all.
        var list = SignedList.Read(offer.List.Bytes, offer.List.Signature, keys);
        if (list.Version <= here.Version) throw new UpdateException(UpdateProblem.Unreadable);

        var package = here.File(list.FileName);
        var fetched = here.File(FetchName);
        var signature = here.File(SignatureName);
        var listFile = here.File(ListName);
        // Outside the try: without the lock, what lies there is another window's, and nothing of it is deleted.
        using var folder = await LockAsync(here, ct);
        try
        {
            // Velopack takes a file that is there for a good one.
            if (File.Exists(package) && !await FitsAsync(package, list, ct)) File.Delete(package);
            // To our own name first: Velopack removes the version that is ready even when its own download fails.
            if (!File.Exists(package))
            {
                // The update program unpacks it beside the old version: told now, before a byte is written.
                if (_disk.AvailableBytes(here.Packages) < (2 * list.Size) + SpareBytes)
                {
                    throw new UpdateException(UpdateProblem.DiskFull);
                }

                await feed.DownloadAsync(offer with { List = list }, fetched, progress, ct);
            }

            // Before that removal too: a disk that is full here must not cost the version that is ready.
            WriteTemporary(signature, Encoding.ASCII.GetBytes(list.Signature));
            WriteTemporary(listFile, list.Bytes);
            ct.ThrowIfCancellationRequested();

            var asset = Asset(list.Version);
            asset.Size = list.Size;
            asset.SHA256 = list.Sha256;
            await new UpdateManager(new Source(fetched), options: null, _locator).DownloadUpdatesAsync(
                new UpdateInfo(asset, isDowngrade: false), progress: null, CancellationToken.None);

            try
            {
                // The list last: with it the package counts.
                File.Move(signature + Temporary, signature, overwrite: true);
                File.Move(listFile + Temporary, listFile, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Without them the package is of no use, and it takes room on the disk.
                DeleteList(here);
                Delete(package);
                throw;
            }
        }
        catch (ChecksumFailedException e)
        {
            throw new UpdateException(UpdateProblem.Damaged, e);
        }
        catch (AcquireLockFailedException e)
        {
            throw new UpdateException(UpdateProblem.InUse, e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw UpdateException.OfFile(e);
        }
        finally
        {
            Delete(fetched);
            Delete(signature + Temporary);
            Delete(listFile + Temporary);
        }

        return new ReadyUpdate(list.Version, list.Sha256);
    }

    private static void WriteTemporary(string file, byte[] bytes)
    {
        // CreateNew after a delete: Create would write through a link that lies there.
        var temporary = file + Temporary;
        File.Delete(temporary);
        using var to = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        to.Write(bytes);
        to.Flush(flushToDisk: true);
    }

    private static void DeleteList(Installation here)
    {
        foreach (var name in (string[])[ListName, SignatureName])
        {
            Delete(here.File(name));
            Delete(here.File(name + Temporary));
        }
    }

    // Packages of versions above ours, also the .partial that a process killed while Velopack checked one leaves (up to
    // 500 MB), and only files named as ours are. False when one could not be deleted.
    private static bool DeleteNewer(Installation here, string? keep)
    {
        if (!Directory.Exists(here.Packages)) return true;

        var all = true;
        foreach (var file in Directory.GetFiles(here.Packages))
        {
            var name = Path.GetFileName(file);
            if (name != keep && name.Split('-') is [_, var number, _] && ReleaseVersion.Parse(number) is { } version
                && (name == SignedList.PackageName(version) || name == SignedList.PackageName(version) + ".partial")
                && version > here.Version)
            {
                Delete(file);
                all &= !File.Exists(file);
            }
        }

        return all;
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

    // Velopack's way to the package, which is here already and checked. It has no list to give: only ReleaseFeed asks the
    // network what there is.
    private sealed class Source(string fetched) : IUpdateSource
    {
        public Task<VelopackAssetFeed> GetReleaseFeed(
            IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, VelopackAsset? latestLocalRelease = null) =>
            Task.FromResult(new VelopackAssetFeed { Assets = [] });

        public Task DownloadReleaseEntry(
            IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> progress,
            CancellationToken cancelToken = default)
        {
            File.Move(fetched, localFile, overwrite: true);
            return Task.CompletedTask;
        }
    }
}
