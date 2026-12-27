using Curio.Core.Files;
using Curio.Core.Import;
using Curio.Core.Thumbs;
using Curio.Core.Time;
using Curio.Data.Library;
using Curio.Media.Files;
using Curio.Media.Imaging;
using Curio.Media.Previews;
using Curio.Media.Video;

namespace Curio.App.Services;

/// <summary>Which library to open: <paramref name="Create"/> makes a new one in <paramref name="Root"/>, otherwise it must exist.</summary>
public sealed record HostOpenRequest(string Root, bool Create);

/// <summary>Where <see cref="LibraryHost.OpenAsync(HostOpenRequest, PlatformServices, IProgress{OpenStage}, CancellationToken)"/> is, for the opening page.</summary>
public enum OpenStage { Locking, Migrating, Repairing, Ready }

/// <summary>Why a library did not open.</summary>
public enum OpenFailure
{
    /// <summary>Another process (or this one) has it open.</summary>
    Locked,

    /// <summary>Made by a newer version of the app.</summary>
    TooNew,

    /// <summary>Made by an early test version of the app, which this one cannot bring up to date.</summary>
    TooOld,

    /// <summary>The folder is Curio's own program folder or lies in it, which an uninstall deletes.</summary>
    InProgramFolder,

    /// <summary>There is no <c>library.db</c> where a library was to be opened.</summary>
    NotALibrary,

    /// <summary>There is a <c>library.db</c> where a library was to be created.</summary>
    AlreadyExists,

    /// <summary>A SQLite error or an unreadable file (<see cref="LibraryOpenException.Detail"/> has the message).</summary>
    Unreadable,
}

/// <summary>The one failure <see cref="LibraryHost"/> reports for opening; everything opened before it is closed again.</summary>
public sealed class LibraryOpenException(OpenFailure failure, string? detail, Exception? inner = null)
    : Exception(detail is null ? $"The library could not be opened: {failure}." : $"The library could not be opened: {failure} ({detail}).", inner)
{
    public OpenFailure Failure { get; } = failure;

    /// <summary>The underlying message (for <see cref="OpenFailure.Unreadable"/>), or null.</summary>
    public string? Detail { get; } = detail;

    private const int SqliteCorrupt = 11;   // SQLITE_CORRUPT
    private const int SqliteNotADb = 26;    // SQLITE_NOTADB

    /// <summary>
    /// The database file itself is damaged (also when a migration failed on that): a backup can replace it. Not for a busy,
    /// locked or inaccessible one, which a backup would not help.
    /// </summary>
    public bool DatabaseDamaged
    {
        get
        {
            if (Failure != OpenFailure.Unreadable) return false;
            for (var e = InnerException; e is not null; e = e.InnerException)
            {
                if (e is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: SqliteCorrupt or SqliteNotADb }) return true;
            }

            return false;
        }
    }
}

/// <summary>Which of the two library locations a <see cref="SyncFolderNotice"/> is about.</summary>
public enum SyncTarget { Database, FilesRoot }

/// <summary>
/// Something the host found that the user should hear about; the shell shows banners for them (Task 12). Found while opening
/// they are in <see cref="LibraryHost.StartupNotices"/>; later ones arrive through <see cref="LibraryHost.Notice"/>.
/// </summary>
public abstract record HostNotice;

/// <summary>The database folder or the files root is synced by a cloud client or on a network drive (spec §3).</summary>
public sealed record SyncFolderNotice(SyncFolderHit Hit, SyncTarget Target) : HostNotice;

/// <summary><c>PRAGMA quick_check</c> found a problem: <paramref name="Detail"/> is what it said.</summary>
public sealed record IntegrityNotice(string Detail) : HostNotice;

/// <summary>The stored tag rules form a loop, so none of them is applied (<c>TagService.RulesBroken</c>).</summary>
public sealed record TagRulesNotice : HostNotice;

/// <summary>An unfinished files-root move could not be resumed (target unplugged or refused): <paramref name="Error"/> is why.</summary>
public sealed record MovePendingNotice(string Target, string Error) : HostNotice;

/// <summary>The library opened without its files folder <paramref name="FilesRoot"/> (unplugged, missing or not this library's).</summary>
/// <param name="AnotherLibrary">The folder carries another library's mark: it can never be taken as this one's.</param>
public sealed record FilesRootUnavailableNotice(string FilesRoot, bool AnotherLibrary = false) : HostNotice;

/// <summary>
/// What became of a files-root move the user abandoned and the open finished: <paramref name="Unreachable"/> when its
/// folder cannot be reached (it is tried again at the next open), else how many files stay there.
/// </summary>
public sealed record MoveAbandonedNotice(string Target, bool Unreachable, int? Kept) : HostNotice;

/// <summary>A job type paused (<paramref name="Reason"/>: <c>disk_full</c>, <c>store_error</c>, ...) or, with a null reason, resumed.</summary>
public sealed record PauseNotice(string JobType, string? Reason) : HostNotice;

/// <summary>What <see cref="LibraryHost.ExportAsync"/> did: the batch of the new job, or why the target was refused.</summary>
public sealed record ExportStart(Curio.Data.Export.ExportTargetProblem? Problem, long? BatchId, ExportWait Wait = ExportWait.None);

/// <summary>What an export that was just started waits for: another export, the move of the library, or what pauses all.</summary>
public enum ExportWait { None, Running, Move, FilesFolder, Database }

/// <summary>The files and a restored database were brought together (<see cref="Curio.Data.Maintenance.RestoreReconcileResult"/>).</summary>
public sealed record RestoredNotice(int Held, int LiveAgain, int SetAside, string? MoveTarget, bool Complete) : HostNotice;

/// <summary>The daily backup failed.</summary>
public sealed record BackupFailedNotice(string Detail) : HostNotice;

/// <summary>This version opened the library for the first time and no backup could be made before.</summary>
public sealed record VersionBackupFailedNotice(string Detail) : HostNotice;

/// <summary>The bundled ffmpeg is missing or was changed: videos get no thumbnails and loops until it is reinstalled.</summary>
public sealed record FfmpegNotice(FfmpegStatus Status) : HostNotice;

/// <summary>The machine-specific services the host is built on (Windows ones in the app, fakes in tests).</summary>
public sealed record PlatformServices(IClock Clock, IFileStore Files, IRecycleBin RecycleBin, ISyncFolderDetector SyncDetector, IFreeSpace FreeSpace,
    string AppFolder, string? AppVersion = null, string? ProgramFolder = null)
{
    /// <summary>Whether nothing of a library may go into <paramref name="path"/> (<see cref="ProgramFolderCheck"/>). Looks at the disk.</summary>
    public bool InProgramFolder(string path) => ProgramFolderCheck.Holds(ProgramFolder, path, new FinalPaths());
}

/// <summary>
/// The media side of an open library. <paramref name="Video"/> and <paramref name="Ffmpeg"/> are null while ffmpeg is missing
/// or changed; <paramref name="Loops"/> still makes the loops of GIF and WebP animations then.
/// </summary>
public sealed record MediaServices(MediaAnalyzer Analyzer, IThumbnailMaker Thumbnails, IVideoProbe? Video, FfmpegTools? Ffmpeg, PreviewLoopMaker? Loops);

/// <summary>Test seams of the host (the App tests see them through <c>InternalsVisibleTo</c>); the app uses none.</summary>
internal sealed record HostOptions
{
    /// <summary>Replaces the located ffmpeg.</summary>
    public FfmpegTools? Ffmpeg { get; init; }

    /// <summary>Called with the name of each start-up and shutdown step as it completes; an exception it throws fails that step.</summary>
    public Action<string>? Step { get; init; }

    /// <summary>Runs (and may throw) before a pending files-root move is resumed, standing in for the move.</summary>
    public Func<Task>? ResumeMoveHook { get; init; }

    /// <summary>Wraps the analyzer the import pipeline uses (the maintenance steps use the real one).</summary>
    public Func<Curio.Data.Library.LibrarySession, IMediaAnalyzer, IMediaAnalyzer>? WrapAnalyzer { get; init; }

    /// <summary>Replaces <see cref="Task.Delay(TimeSpan, CancellationToken)"/> in the maintenance runner.</summary>
    public Func<TimeSpan, CancellationToken, Task>? MaintenanceDelay { get; init; }

    /// <summary>Called on the worker when maintenance's <c>quick_check</c> has run.</summary>
    public Action? QuickChecked { get; init; }
}
