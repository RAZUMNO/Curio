using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Core.Library;
using Curio.Data.Export;
using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Repositories;
using Curio.Data.Sql;
using Curio.Data.Thumbs;

namespace Curio.Data.Maintenance;

/// <summary>How a files-root move (or its resume) ended.</summary>
public enum MoveOutcome
{
    /// <summary><see cref="MoveFilesRoot.ResumePendingAsync"/> found nothing to finish.</summary>
    NothingPending,

    /// <summary>The library is at the new root and no old copy is left.</summary>
    Moved,

    /// <summary>
    /// The library is at the new root, but old copies are left in <see cref="MoveResult.PendingCleanupRoot"/>: the cleanup was
    /// cancelled, or kept files it could not prove are copied (a <c>move_leftovers</c> finding names the root). The next
    /// <see cref="MoveFilesRoot.ResumePendingAsync"/> tries again.
    /// </summary>
    MovedCleanupPending,
}

/// <summary>What <see cref="MoveFilesRoot.AbandonPendingAsync"/> did.</summary>
/// <param name="Target">The abandoned move's target, or null when none was pending.</param>
/// <param name="TargetUnreachable">The target cannot be reached: the move stays pending until it can.</param>
/// <param name="KeptCount">Files still in the target's library folders; null when the target could not be listed.</param>
public sealed record AbandonResult(string? Target, bool TargetUnreachable, int? KeptCount)
{
    /// <summary>
    /// The folder at the target is not marked as this move's and holds something: nothing there was touched, and the move
    /// stays pending.
    /// </summary>
    public bool TargetNotOurs { get; init; }
}

/// <param name="KeptCount">Files left in the old root's library folders (kept, or not reached before a cancellation).</param>
/// <param name="PendingCleanupRoot">The old root whose cleanup is pending, or null.</param>
public sealed record MoveResult(MoveOutcome Outcome, int KeptCount, string? PendingCleanupRoot)
{
    internal static readonly MoveResult NothingPending = new(MoveOutcome.NothingPending, 0, null);
    internal static readonly MoveResult Moved = new(MoveOutcome.Moved, 0, null);
}

/// <summary>
/// Move files root (spec §3, ST-M1-11): copy every library file to the new root and verify it, switch the setting in one
/// transaction, then delete the old copies. Only what the library owns moves: the shard folders <c>00</c>–<c>ff</c>,
/// <c>.staging</c> and <c>.trash</c> (their files, whatever their names); anything else in the old root stays.
/// <para>
/// Every file is copied, also on the same volume (a rename would leave the library split between two roots until the
/// switch): to a temporary name in <c>&lt;new root&gt;/.move-tmp</c>, hashed while it is read, flushed, read back and
/// compared, and only then renamed to its final name, so a half-written or unverified copy never has a library name. The
/// whole move holds import, preview loop and export jobs (<see cref="JobScheduler.HoldAsync"/>: queued, not refused) and then the
/// <see cref="MaintenanceGate"/> exclusively (trash, restore, purge, Import review actions, the library check and settings
/// saves are refused or wait); the hold is always taken first. Before the switch the old root is scanned again for late
/// arrivals.
/// </para>
/// <para>
/// The files folder is proven to be the library's (<c>LibrarySession.ProveFilesRoot</c>) before anything is copied, again
/// before the switch, and before old copies are deleted: a drive swapped while the library is open refuses the move.
/// The target carries the library's mark (<see cref="LibraryMarker"/>) with the move's id from before the first copy: a
/// resume or an abandon touches it only while it does (an empty target without a mark is started again), so another folder
/// or library found at that path later is left alone. The old root takes the same id before the switch, and the cleanup
/// deletes there only while it is still there.
/// </para>
/// <para>
/// Crash safety: the DB says at every moment which root is the library's, and that root is whole. Before anything is
/// copied, <c>files_root_move_pending</c> names the target; the old root stays the files root until the switch, so a
/// crash leaves the old root whole and partial copies at the target (a resumed copy drops those whose files left their
/// place meanwhile; <see cref="AbandonPendingAsync"/> removes them). The switch transaction sets <c>files_root</c> to the
/// target, records the old root in <c>files_root_move_cleanup</c>, drops the pending key, and moves the findings' paths
/// with the files; from then on the new root is whole, and only a move changes <c>files_root</c> (settings saves keep
/// it). An old copy is deleted only after the switch, never in the committed files root or a folder nested with it, and
/// only once its bytes are verified (size and SHA-256) under the files root the DB has committed: its copy (by this run,
/// or again after a restart), or those bytes where the DB now says they are, unless the file is named after bytes the library has purged
/// (<c>known_hashes</c> says <c>deleted</c>, and no row or review item holds them). Anything else is kept: the cleanup key
/// stays, a <c>move_leftovers</c> finding names the old root, and no new move starts until it is dealt with.
/// <see cref="ResumePendingAsync"/> finishes whichever step was interrupted; call it first at start-up.
/// </para>
/// </summary>
public sealed class MoveFilesRoot
{
    /// <summary><see cref="ArgumentException"/> message key: the target is not a fully qualified path.</summary>
    public const string InvalidTarget = "move_files_root.invalid";

    /// <summary>Message key: the target is the files root, lies inside it, or holds it.</summary>
    public const string NestedTarget = "move_files_root.nested";

    /// <summary>Message key: the target is the library folder or holds it, is or holds the backup folder (the default one too, even while a custom one is set), or lies in <c>.backup-tmp</c>.</summary>
    public const string ReservedTarget = "move_files_root.reserved";

    /// <summary>Message key: the target is on a network drive (<see cref="ISyncFolderDetector"/>).</summary>
    public const string NetworkTarget = "move_files_root.network";

    /// <summary>Message key: the target is not empty (and not the target of this library's unfinished move).</summary>
    public const string NonEmptyTarget = "move_files_root.not_empty";

    /// <summary>Message key: the target's volume lacks room for the files plus <see cref="DiskFull.ReserveBytes"/>.</summary>
    public const string NoSpaceAtTarget = "move_files_root.no_space";

    /// <summary>
    /// Message key: an earlier move's cleanup keeps old copies it cannot prove are copied (see <see cref="PendingCleanupRoot"/>
    /// and the <c>move_leftovers</c> finding); a new move would forget them. Deal with those files first.
    /// </summary>
    public const string CleanupPending = "move_files_root.cleanup_pending";

    /// <summary>
    /// <see cref="InvalidOperationException"/> message key: the files root cannot be reached (it lists neither <c>.staging</c>
    /// nor <c>.trash</c>, which opening a library creates: a drive unplugged, a share dropped, the folder renamed away). Its
    /// folders would look empty, so nothing is moved; reconnect it and try again.
    /// </summary>
    public const string UnreachableRoot = "move_files_root.unreachable";

    /// <summary>
    /// <see cref="InvalidOperationException"/> message key: a library folder of the files root (a shard folder, <c>.staging</c>
    /// or <c>.trash</c>) is, or holds, a link (not a cloud placeholder), to a file or to a folder
    /// (<see cref="IFileStore.IsLink"/>). What lies behind a link is not the library's to copy or to delete. Replace
    /// each such link with what it points to first.
    /// </summary>
    public const string LinkedFiles = "move_files_root.linked_files";

    /// <summary>
    /// <see cref="InvalidOperationException"/> message key from <see cref="AbandonPendingAsync"/>: the move has switched, so
    /// there is nothing to give up; its cleanup is left (<see cref="ResumePendingAsync"/>).
    /// </summary>
    public const string AlreadySwitched = "move_files_root.already_switched";

    /// <summary>
    /// <see cref="InvalidOperationException"/> message key: the folder at the unfinished move's target is no longer marked as
    /// this move's and holds something, perhaps another library's files. Nothing there is touched and the move stays pending.
    /// </summary>
    public const string TargetNotOurs = "move_files_root.target_not_ours";

    /// <summary>Message key: neither the target nor the folder above it is there: its drive is not connected.</summary>
    public const string TargetUnreachable = "move_files_root.target_unreachable";

    /// <summary>
    /// Message key: the files root is this library's and carries its mark, but the move's id cannot be written into it (a
    /// full drive: the mark needs a few KB; or a program holds it). Nothing is switched; the move stays pending.
    /// </summary>
    public const string OldRootNotWritable = "move_files_root.old_root_not_writable";

    /// <summary>
    /// Message key: the files root is a custom folder without this library's mark that holds stored files the library does
    /// not know, perhaps another library's. A move would take them along: the user confirms the folder first
    /// (<c>LibrarySession.ConfirmFilesRootAsync</c>).
    /// </summary>
    public const string FolderNotProven = "move_files_root.folder_not_proven";

    /// <summary>Message key: the target carries another library's mark.</summary>
    public const string ForeignTarget = "move_files_root.foreign_target";

    /// <summary>The finding kind (no file, no path, detail = the old root) while a cleanup has old copies left.</summary>
    public const string LeftoversFinding = "move_leftovers";

    private const string PendingKey = SettingsRepository.MovePendingKey;
    private const string CleanupKey = SettingsRepository.MoveCleanupKey;
    private const string AbandonKey = SettingsRepository.MoveAbandonKey;
    private const string TempFolder = ".move-tmp";
    private const int BufferSize = 1 << 20;
    private const int DeleteAttempts = 3;
    private static readonly TimeSpan DeleteRetryDelay = TimeSpan.FromMilliseconds(100);
    private const double CopyShare = 0.95;   // of the progress; deleting the old copies takes the rest

    private const string Staging = LibraryPaths.StagingFolder;
    private const string Trash = LibraryPaths.TrashFolder;

    /// <summary>The folders Windows keeps at every volume root (compared ignoring case).</summary>
    private static readonly string[] VolumeRootSystemFolders = ["System Volume Information", "$RECYCLE.BIN"];

    /// <summary>The folders the library owns under a files root, named as <see cref="LibraryLayout"/> names them.</summary>
    private static readonly string[] OwnedFolders =
        [.. Enumerable.Range(0, 256).Select(i => i.ToString("x2", CultureInfo.InvariantCulture)), Staging, Trash, LibraryCheck.SetAsideFolder];

    private readonly LibrarySession _s;
    private readonly JobScheduler _scheduler;
    private readonly ISyncFolderDetector _detector;
    private readonly IFreeSpace _space;

    public MoveFilesRoot(LibrarySession session, JobScheduler scheduler, ISyncFolderDetector detector, IFreeSpace freeSpace)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(detector);
        ArgumentNullException.ThrowIfNull(freeSpace);
        _s = session;
        _scheduler = scheduler;
        _detector = detector;
        _space = freeSpace;
    }

    /// <summary>
    /// True when a move or an abandon starts to wait for the running export to finish, false when that wait is over, also
    /// by a cancellation. Raised on the caller's thread or a worker.
    /// </summary>
    public event Action<bool>? WaitingForExport;

    /// <summary>Test hook: after this many files were copied (not found copied already) the run fails with an <see cref="IOException"/>; −1 is off.</summary>
    internal int ThrowAfterFilesForTests { get; set; } = -1;

    /// <summary>Test hook: runs once the import hold and the exclusive gate are held, before anything else.</summary>
    internal Func<Task>? WhileHeldForTests { get; init; }

    /// <summary>
    /// Moves the files root to <paramref name="newRoot"/>, reporting progress from 0 to 1 (by bytes while copying). Waits for
    /// the running export, then for running imports, and for the maintenance gate first. Before the switch, cancellation, an I/O error or a crash leave
    /// the move pending: the old root stays the library's, and <see cref="ResumePendingAsync"/> (or this method with the
    /// same target) goes on from there. Once the switch committed the move is done: a cancellation only stops the cleanup,
    /// and the result says <see cref="MoveOutcome.MovedCleanupPending"/>. A different target replaces an unfinished move;
    /// that move's copies stay where they are (<see cref="AbandonPendingAsync"/> first removes them).
    /// </summary>
    /// <exception cref="ArgumentException">The target is refused before this move writes anything; the message is one of the
    /// <c>move_files_root.*</c> keys above (followed by the parameter name), for M1b to localize. Only an earlier move's
    /// pending cleanup may have run (verified old copies deleted) before a <see cref="CleanupPending"/> or
    /// <see cref="NonEmptyTarget"/> refusal.</exception>
    /// <exception cref="MoveRefusedException">Refused before anything is written or deleted (the message is the key):
    /// <see cref="UnreachableRoot"/> (the files root cannot be reached) or <see cref="LinkedFiles"/> (a library folder is or
    /// holds a link). Found only by the re-scan for late arrivals, they leave the move pending instead.</exception>
    /// <exception cref="IOException">A file or a library folder could not be read, listed, copied or verified (also
    /// <see cref="UnauthorizedAccessException"/>); nothing was switched.</exception>
    /// <exception cref="OperationCanceledException">Cancelled before the switch; the move stays pending.</exception>
    public async Task<MoveResult> RunAsync(string newRoot, IProgress<double> progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(newRoot);
        ArgumentNullException.ThrowIfNull(progress);
        var target = LibraryPaths.Normalize(newRoot) ?? throw new ArgumentException(InvalidTarget, nameof(newRoot));
        // Starting this move again takes back an unfinished abandon of it, also when the start is then refused or cancelled:
        // otherwise the next open would abandon the move the user has just asked for.
        if (PendingTarget is { } asked && LibraryPaths.SamePath(asked, target) && !Unreachable(target)) await ForgetAbandonAsync().ConfigureAwait(false);
        var report = new MoveProgress(progress, CopyShare);
        MoveResult result;
        // Exports first: waiting for a long one holds nothing else back, so imports go on meanwhile.
        await using ((await HoldExportsAsync(ct).ConfigureAwait(false)).ConfigureAwait(false))
        await using ((await _scheduler.HoldAsync(ImportPipeline.JobType, ct).ConfigureAwait(false)).ConfigureAwait(false))
        // Preview loops read the stored files, and an open file cannot be moved or removed on Windows.
        await using ((await _scheduler.HoldAsync(PreviewLoopJob.JobType, ct).ConfigureAwait(false)).ConfigureAwait(false))
        using (await _s.Maintenance.EnterExclusiveAsync(ct).ConfigureAwait(false))
        {
            if (WhileHeldForTests is { } hook) await hook().ConfigureAwait(false);
            ProveRoot();
            var oldRoot = _s.Layout.FilesRoot;   // fixed while the gate is held
            var pending = ReadSetting(PendingKey);
            Validate(oldRoot, target, nameof(newRoot));
            // Before anything is written: with its drive away, the folder would be taken for a new, empty one.
            if (Unreachable(target)) throw new MoveRefusedException(TargetUnreachable);
            RequireProvenFolder();
            var resuming = pending is not null && LibraryPaths.SamePath(pending, target);
            // Before anything deletes or writes: the target of a move gone on with must still be that move's.
            var moveId = resuming ? ResumableId(target) : null;
            var sources = Scan(oldRoot);
            if (_space.AvailableBytes(target) < BytesToCopy(sources, target) + DiskFull.ReserveBytes)
                throw new ArgumentException(NoSpaceAtTarget, nameof(newRoot));

            // An earlier move's cleanup is finished first (after the checks, so a refused target deletes nothing; before the
            // emptiness check, so moving back to that root works). While it keeps old copies, no new move starts: its key
            // would be replaced and those copies forgotten.
            if (ReadSetting(CleanupKey) is { } leftover
                && await CleanUpAsync(leftover, oldRoot, null, new MoveProgress(NoProgress.Instance, 0), ct).ConfigureAwait(false) is
                    { Outcome: MoveOutcome.MovedCleanupPending })
            {
                ct.ThrowIfCancellationRequested();
                throw new ArgumentException(CleanupPending, nameof(newRoot));
            }

            if (!resuming) ValidateEmpty(target, nameof(newRoot));
            if (pending is not null && !LibraryPaths.SamePath(pending, target))
                Trace.TraceWarning($"Move files root: the unfinished move to '{pending}' is replaced by a move to '{target}'; its copies stay there.");

            var libraryId = await _s.EnsureLibraryIdAsync().ConfigureAwait(false);
            moveId ??= LibraryMarker.NewId();
            await _s.Db.Writer.RunAsync((c, tx) =>
            {
                SettingsRepository.Put(c, tx, PendingKey, target);
                SettingsRepository.Put(c, tx, SettingsRepository.MoveIdKey, moveId);
                SettingsRepository.Remove(c, tx, AbandonKey);
                return 0;
            }, ct).ConfigureAwait(false);
            _s.Crash.Hit(CrashPoint.MoveAfterPending);
            _s.Files.EnsureDirectory(target);
            // Unmarked, a resume could not tell this target's copies from another folder's files: then nothing is copied.
            if (!LibraryMarker.TryWrite(_s.Files, target, libraryId, moveId, LibraryMarker.Target))
                throw new IOException($"The new files folder '{target}' cannot be written to.");
            _s.Crash.Hit(CrashPoint.MoveAfterTargetMarker);
            var verified = await CopyAllAsync(oldRoot, target, moveId, sources, report, ct).ConfigureAwait(false);
            // A drive may have been swapped meanwhile: what is copied, deleted and switched to is judged by these folders.
            ProveRoot();
            RequireTarget(target, moveId);
            DropStaleCopies(target, verified, ct);
            var oldMarked = await MarkOldRootAsync(oldRoot, libraryId, moveId).ConfigureAwait(false);
            RequireProvenFolder();   // a file the library does not know may have come in during the copy
            _s.Crash.Hit(CrashPoint.MoveAfterOldMarker);
            ProveRoot();
            RequireTarget(target, moveId);
            // Commits fully, or not at all if cancelled while queued.
            await SwitchAsync(oldRoot, target, oldMarked ? moveId : null, ct).ConfigureAwait(false);
            _s.SwitchFilesRoot(target, keepVouched: true);
            _s.Crash.Hit(CrashPoint.MoveAfterSwitch);
            LibraryMarker.TryWrite(_s.Files, target, libraryId);   // the move is over there; a mark that keeps its id does no harm
            _s.Crash.Hit(CrashPoint.MoveAfterTargetUnmarked);
            result = await CleanUpAsync(oldRoot, target, verified, report, ct).ConfigureAwait(false);   // a cancellation stops only this
        }

        report.Finish();
        return result;
    }

    /// <summary>
    /// Stops reminding the user of an earlier move's old copies: the cleanup key and the <c>move_leftovers</c> finding go,
    /// so a new move is possible again. Nothing is deleted or looked at: the old folder stays as it is, or stays deleted.
    /// </summary>
    /// <exception cref="LibraryBusyException">A move holds or waits for the library's files; nothing changed.</exception>
    public async Task ForgetPendingCleanupAsync()
    {
        using var gate = _s.Maintenance.TryEnterShared() ?? throw new LibraryBusyException();
        await EndCleanupAsync(null).ConfigureAwait(false);
    }

    /// <summary>The old root of a switched move whose old copies are not all deleted yet (M1b can show it), or null.</summary>
    public string? PendingCleanupRoot => ReadSetting(CleanupKey);

    /// <summary>The target of a move that is not switched yet (to resume or abandon), or null.</summary>
    public string? PendingTarget => ReadSetting(PendingKey);

    /// <summary>
    /// True when <see cref="AbandonPendingAsync"/> was asked for and did not finish (cancelled, a failure, a crash): at the
    /// next open call it again instead of <see cref="ResumePendingAsync"/>, which would run the move the user gave up.
    /// </summary>
    public bool AbandonRequested => PendingTarget is not null && ReadSetting(AbandonKey) is not null;

    /// <summary>
    /// Finishes an interrupted move: an unfinished copy goes on (<see cref="RunAsync"/> with the pending target), and after
    /// a switch the old copies whose bytes are verified under the files root are deleted. A cancellation of the cleanup
    /// returns <see cref="MoveOutcome.MovedCleanupPending"/>.
    /// <para>
    /// Start-up order (M1b): open the library, call this first, then <see cref="LibraryCheck.RepairStagingAsync"/>, then
    /// <see cref="LibraryCheck.RunStartupSlicesAsync"/>, and only then let import jobs run. Resuming first means repair and
    /// the check look at the root the move ends on; either root is whole if the order is broken (the tests cover repair
    /// first), but a cleanup after repair has to account for every staged copy repair consumed by its bytes.
    /// </para>
    /// </summary>
    /// <exception cref="ArgumentException">A pending target is refused now (say, it became a network drive), as by
    /// <see cref="RunAsync"/>; <see cref="AbandonPendingAsync"/> gives that move up.</exception>
    public async Task<MoveResult> ResumePendingAsync(IProgress<double> progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(progress);
        // Resuming is asking for the move: an earlier abandon that did not finish is off.
        await ForgetAbandonAsync().ConfigureAwait(false);
        if (ReadSetting(PendingKey) is { } pending) return await RunAsync(pending, progress, ct).ConfigureAwait(false);
        if (ReadSetting(CleanupKey) is null) return MoveResult.NothingPending;
        var report = new MoveProgress(progress, 0);
        MoveResult result;
        using (await _s.Maintenance.EnterExclusiveAsync(ct).ConfigureAwait(false))
        {
            // Old copies are deleted only against the files under the files root: they must be there.
            ProveRoot();
            // A crash right after the switch leaves the move's id in the new root's mark.
            if (_s.Marker(_s.Layout.FilesRoot) is { Verdict: MarkerVerdict.Ours, Move: not null })
                LibraryMarker.TryWrite(_s.Files, _s.Layout.FilesRoot, await _s.EnsureLibraryIdAsync().ConfigureAwait(false));
            result = ReadSetting(CleanupKey) is { } oldRoot
                ? await CleanUpAsync(oldRoot, _s.Layout.FilesRoot, null, report, ct).ConfigureAwait(false)
                : MoveResult.NothingPending;
        }

        report.Finish();
        return result;
    }

    private async Task<IAsyncDisposable> HoldExportsAsync(CancellationToken ct)
    {
        var hold = _scheduler.HoldAsync(ExportJob.JobType, ct);
        if (hold.IsCompleted) return await hold.ConfigureAwait(false);
        WaitingForExport?.Invoke(true);
        try
        {
            return await hold.ConfigureAwait(false);
        }
        finally
        {
            WaitingForExport?.Invoke(false);
        }
    }

    // Under the exclusive gate, before anything that trusts the files under the files root: they must be the library's.
    private void ProveRoot()
    {
        // A folder that cannot be reached at all refuses the move and no more: the drive may be back at the next try.
        if (!LibraryPaths.CanReachFilesRoot(_s.Files, _s.Layout.FilesRoot) || !_s.ProveFilesRoot())
            throw new MoveRefusedException(UnreachableRoot);
    }

    private void RequireProvenFolder()
    {
        if (_s.FilesRootNeedsConfirmation()) throw new MoveRefusedException(FolderNotProven);
    }

    private bool IsEndOfMove(string folder, string? moveId, string role) =>
        moveId is not null && _s.Marker(folder) is { Verdict: MarkerVerdict.Ours } mark && mark.Move == moveId && mark.Role == role;

    private bool IsTargetOf(string target, string? moveId) => IsEndOfMove(target, moveId, LibraryMarker.Target);

    /// <summary>No mark but perhaps ours, and nothing else: there is nothing there to lose.</summary>
    private bool IsUnusedTarget(string target) =>
        _s.Marker(target).Verdict is MarkerVerdict.None or MarkerVerdict.Ours && !_s.Files.Exists(target) && IsEmptyFolder(_s.Files, target);

    /// <summary>
    /// The id to go on with at the pending move's target. An unused target is started again under the stored id, so that the
    /// folder marked before (on a drive that is away now) stays this move's; null only when none is stored.
    /// </summary>
    /// <exception cref="MoveRefusedException"><see cref="TargetNotOurs"/>.</exception>
    private string? ResumableId(string target)
    {
        var moveId = ReadSetting(SettingsRepository.MoveIdKey);
        if (IsTargetOf(target, moveId) || IsUnusedTarget(target)) return moveId;
        throw new MoveRefusedException(TargetNotOurs);
    }

    private void RequireTarget(string target, string moveId)
    {
        if (!IsTargetOf(target, moveId)) throw new MoveRefusedException(TargetNotOurs);
    }

    // The old root takes the move's id only when it is, or can be shown to be, this library's folder: a mark written on
    // weak evidence could claim another library's. One that carries the library's mark must take the id: without it the
    // cleanup could not tell the folder again, and would never run.
    private async Task<bool> MarkOldRootAsync(string oldRoot, string libraryId, string moveId)
    {
        await _s.ClaimFilesRootAsync(_s.Layout).ConfigureAwait(false);
        if (_s.Marker(oldRoot).Verdict != MarkerVerdict.Ours) return false;
        if (!LibraryMarker.TryWrite(_s.Files, oldRoot, libraryId, moveId, LibraryMarker.Source))
            throw new MoveRefusedException(OldRootNotWritable);
        return true;
    }

    private async Task ForgetAbandonAsync()
    {
        if (ReadSetting(AbandonKey) is null) return;
        await _s.Db.Writer.RunAsync((c, tx) => { SettingsRepository.Remove(c, tx, AbandonKey); return 0; }, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Gives up an unfinished (not yet switched) move. Under the same holds and the exclusive gate as a move: each file
    /// in the target's library folders whose twin at the same place in the files root verifies (size and SHA-256) is
    /// deleted, the move's temporary folder is emptied, emptied library folders go, and the pending target is forgotten.
    /// The files root is never touched, and a target file without a verified twin stays (it is not provably the move's
    /// copy of a library file). Does nothing when no move is pending; cancellation leaves the move pending.
    /// </summary>
    /// <returns>What is left: a target that cannot be reached keeps the move pending (and abandoned: the next call tries
    /// again), else the files the target still holds because no twin in the files root could be proven.</returns>
    /// <exception cref="MoveRefusedException"><see cref="AlreadySwitched"/>: only the switched move's cleanup is left.</exception>
    public async Task<AbandonResult> AbandonPendingAsync(CancellationToken ct)
    {
        var files = _s.Files;
        // Remembered first, whatever the token says: cut short, it is finished at the next open.
        if (ReadSetting(PendingKey) is not null)
            await _s.Db.Writer.RunAsync((c, tx) => { SettingsRepository.Put(c, tx, AbandonKey, "1"); return 0; }, CancellationToken.None).ConfigureAwait(false);
        // Exports first: waiting for a long one holds nothing else back, so imports go on meanwhile.
        await using ((await HoldExportsAsync(ct).ConfigureAwait(false)).ConfigureAwait(false))
        await using ((await _scheduler.HoldAsync(ImportPipeline.JobType, ct).ConfigureAwait(false)).ConfigureAwait(false))
        // Preview loops read the stored files, and an open file cannot be moved or removed on Windows.
        await using ((await _scheduler.HoldAsync(PreviewLoopJob.JobType, ct).ConfigureAwait(false)).ConfigureAwait(false))
        using (await _s.Maintenance.EnterExclusiveAsync(ct).ConfigureAwait(false))
        {
            if (ReadSetting(PendingKey) is not { } pending)
            {
                if (ReadSetting(CleanupKey) is not null) throw new MoveRefusedException(AlreadySwitched);
                return new AbandonResult(null, false, 0);
            }

            if (LibraryPaths.Normalize(pending) is { } asked && Unreachable(asked)) return new AbandonResult(pending, true, 0);
            var root = _s.Layout.FilesRoot;
            var moveId = ReadSetting(SettingsRepository.MoveIdKey);
            var target = LibraryPaths.Normalize(pending);
            if (target is not null && LibraryPaths.AreNested(target, root)) target = null;
            // Only the folder marked as this move's is touched. Another one with something in it keeps the move pending: the
            // drive with the copies may come back.
            var ours = target is not null && IsTargetOf(target, moveId);
            // One mark at both paths is one folder: its "copies" are the originals.
            if (ours && _s.Marker(target!) == _s.Marker(root))
            {
                Trace.TraceWarning($"Move files root: '{target}' and the files root '{root}' show one mark; nothing there is touched.");
                return new AbandonResult(pending, false, null) { TargetNotOurs = true };
            }
            if (target is not null && !ours && !IsUnusedTargetOrUnlisted(target))
            {
                Trace.TraceWarning($"Move files root: '{target}' is not the folder of the abandoned move; nothing there is touched.");
                return new AbandonResult(pending, false, null) { TargetNotOurs = true };
            }

            // Without the files root no copy can be proven a duplicate: all of them stay, and only the move is given up.
            if (_s.FilesRootAvailable && ours && target is not null)
            {
                foreach (var folder in OwnedFolders)
                {
                    // Asked again as it goes: the drive may be swapped under a long comparison.
                    if (!IsTargetOf(target, moveId)) return new AbandonResult(pending, false, null) { TargetNotOurs = true };
                    List<FileStat> copies;
                    try
                    {
                        copies = [.. files.Enumerate(Path.Combine(target, folder))];
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        Trace.TraceWarning($"Move files root: '{Path.Combine(target, folder)}' cannot be listed: {e.Message}");
                        continue;   // told as not checked (CountLeft)
                    }

                    foreach (var st in copies)
                    {
                        ct.ThrowIfCancellationRequested();
                        var twin = Path.Combine(root, folder, Path.GetFileName(st.Path));
                        try
                        {
                            if (files.Stat(twin) is { } t && t.Size == st.Size
                                && await LibraryCheck.Sha256Async(files, twin, ct).ConfigureAwait(false) == await LibraryCheck.Sha256Async(files, st.Path, ct).ConfigureAwait(false))
                                files.Delete(st.Path);
                            else
                                Trace.TraceWarning($"Move files root: '{st.Path}' stays: the files root has no file with its bytes at '{twin}'.");
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                        {
                            Trace.TraceWarning($"Move files root: '{st.Path}' stays: {e.Message}");
                        }
                    }

                    TryRemoveEmptyFolder(Path.Combine(target, folder));
                }

                var tempDir = Path.Combine(target, TempFolder);
                try
                {
                    foreach (var temp in files.Enumerate(tempDir).ToList()) TryDelete(temp.Path);   // the move's unverified or unrenamed copies
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning($"Move files root: '{tempDir}' cannot be listed: {e.Message}");
                }

                TryRemoveEmptyFolder(tempDir);
            }

            // Keys first, marks after: cut short between, a mark keeps a move id nothing asks for. The other way round, a
            // target with kept files would have lost the mark the next try asks for.
            await _s.Db.Writer.RunAsync((c, tx) =>
            {
                SettingsRepository.Remove(c, tx, PendingKey);
                SettingsRepository.Remove(c, tx, AbandonKey);
                SettingsRepository.Remove(c, tx, SettingsRepository.MoveIdKey);
                return 0;
            }, CancellationToken.None).ConfigureAwait(false);
            if (ours && target is not null && IsTargetOf(target, moveId)) LibraryMarker.Remove(files, target);
            if (IsEndOfMove(root, moveId, LibraryMarker.Source))
                LibraryMarker.TryWrite(files, root, await _s.EnsureLibraryIdAsync().ConfigureAwait(false));
            return new AbandonResult(pending, false, CountLeft(pending, root));
        }
    }

    private bool IsUnusedTargetOrUnlisted(string target)
    {
        try
        {
            return IsUnusedTarget(target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Move files root: '{target}' cannot be listed: {e.Message}");
            return false;
        }
    }

    // The target's drive (or the folder above it) is not there: what it holds cannot be cleared up now, nor forgotten.
    private static bool Unreachable(string target) =>
        !Directory.Exists(target) && !(Path.GetDirectoryName(target) is { } parent && Directory.Exists(parent));

    // What the abandoned target still holds in the library's folders; null when that cannot be seen.
    private int? CountLeft(string pending, string root)
    {
        if (LibraryPaths.Normalize(pending) is not { } target || LibraryPaths.AreNested(target, root)) return 0;
        try
        {
            return OwnedFolders.Sum(folder => _s.Files.Enumerate(Path.Combine(target, folder)).Count());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Move files root: '{target}' cannot be listed: {e.Message}");
            return null;
        }
    }

    /// <summary>Refuses a target before anything is written (see the message keys); <see cref="ValidateEmpty"/> comes later.</summary>
    private void Validate(string oldRoot, string target, string paramName)
    {
        var layout = _s.Layout;
        if (LibraryPaths.IsSameOrInside(layout.LibraryRoot, target)
            || LibraryPaths.IsSameOrInside(layout.BackupFolder, target)   // the backup folder would lie in the files root
            || LibraryPaths.IsSameOrInside(LibraryPaths.DefaultLayout(layout.LibraryRoot).BackupFolder, target)   // so would the default one, once a custom folder is reset
            || LibraryPaths.IsSameOrInside(target, layout.BackupTempDir))
        {
            throw new ArgumentException(ReservedTarget, paramName);
        }

        if (LibraryPaths.IsSameOrInside(target, oldRoot) || LibraryPaths.IsSameOrInside(oldRoot, target))
            throw new ArgumentException(NestedTarget, paramName);
        if (_detector.Detect(target) is { Kind: SyncHitKind.NetworkDrive })
            throw new ArgumentException(NetworkTarget, paramName);
    }

    /// <summary>
    /// True when <paramref name="folder"/> (normalised) holds nothing, or does not exist. At a volume root (<c>E:\</c>) the
    /// two folders Windows keeps on every drive, <c>System Volume Information</c> and <c>$RECYCLE.BIN</c> (any case), do not
    /// count, so an empty drive can be a target; anywhere else they do.
    /// </summary>
    internal static bool IsEmptyFolder(IFileStore files, string folder)
    {
        var atVolumeRoot = LibraryPaths.SamePath(Path.GetPathRoot(folder) ?? "", folder);
        return !files.EnumerateEntries(folder)
            .Any(e => !LibraryMarker.IsMarkerName(Path.GetFileName(e)) && !(atVolumeRoot && VolumeRootSystemFolders.Contains(Path.GetFileName(e), StringComparer.OrdinalIgnoreCase)));
    }

    /// <summary>Refuses a new target that holds anything but this library's mark.</summary>
    private void ValidateEmpty(string target, string paramName)
    {
        if (_s.Files.Exists(target) || !IsEmptyFolder(_s.Files, target)) throw new ArgumentException(NonEmptyTarget, paramName);
        switch (_s.Marker(target).Verdict)
        {
            case MarkerVerdict.Foreign: throw new ArgumentException(ForeignTarget, paramName);
            case MarkerVerdict.Unreadable: throw new ArgumentException(NonEmptyTarget, paramName);
        }
    }

    /// <summary>The bytes still to copy: an earlier run's copy of the same size is likely kept (it is verified when reached).</summary>
    private long BytesToCopy(List<Source> sources, string target)
    {
        long bytes = 0;
        foreach (var src in sources)
        {
            if (_s.Files.Stat(Path.Combine(target, src.Relative)) is not { } copy || copy.Size != src.Size) bytes += src.Size;
        }

        return bytes;
    }

    /// <summary>
    /// Copies every owned file of <paramref name="oldRoot"/> to the same place under <paramref name="target"/>, then scans the
    /// old root again until a scan finds nothing new (while the hold and the gate are held nothing should add files; this
    /// is the spec's re-scan for late arrivals). Returns the relative paths whose copies are verified.
    /// </summary>
    private async Task<HashSet<string>> CopyAllAsync(string oldRoot, string target, string moveId, List<Source> sources, MoveProgress report, CancellationToken ct)
    {
        var tempDir = Path.Combine(target, TempFolder);
        foreach (var stale in _s.Files.Enumerate(tempDir).ToList()) _s.Files.Delete(stale.Path);   // an interrupted run's copies
        var verified = new HashSet<string>(StringComparer.Ordinal);
        var copied = 0;
        for (var batch = sources; batch.Count > 0; batch = [.. Scan(oldRoot).Where(s => !verified.Contains(s.Relative))])
        {
            report.AddTotal(batch.Sum(s => s.Size));
            foreach (var src in batch)
            {
                ct.ThrowIfCancellationRequested();
                if (await CopyVerifiedAsync(src, target, moveId, tempDir, report, ct).ConfigureAwait(false)) copied++;
                verified.Add(src.Relative);
                _s.Crash.Hit(CrashPoint.MoveAfterFile);
                if (ThrowAfterFilesForTests >= 0 && copied >= ThrowAfterFilesForTests) throw new IOException("test: move interrupted");
            }
        }

        TryRemoveEmptyFolder(tempDir);
        return verified;
    }

    /// <summary>
    /// Before the switch: deletes the copies under <paramref name="target"/> that an earlier, interrupted run made of files
    /// that have left that place since (trashed, restored or purged, a held item resolved), so they do not come back under
    /// the new root. Everything in the target's library folders is this move's own (the target was empty, or this move's
    /// target, when it began), and only files named as the library names them there are touched: a store name in the shard
    /// its hash names, in <c>.trash</c> or in <c>.staging</c> (nothing in <c>.restored</c> is dropped). A copy stays when a row expects its bytes at that place, or an
    /// Import review item holds it there: the old root lost them meanwhile, and this copy makes the library whole.
    /// A staged copy also stays for a row of the same SHA-256 and extension whose own file is not verified under the target:
    /// start-up repair will place it.
    /// </summary>
    private void DropStaleCopies(string target, HashSet<string> verified, CancellationToken ct)
    {
        var files = _s.Files;
        using var c = _s.Db.OpenReader();   // the rows hold still: imports are held and the gate is held exclusively
        var held = ImportReviewRepository.StagedNames(c);
        foreach (var folder in OwnedFolders)
        {
            foreach (var st in files.Enumerate(Path.Combine(target, folder)).ToList())
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(st.Path);
                if (verified.Contains(Path.Combine(folder, name)) || !LibraryLayout.TryParseStoreName(name, out var sha, out var ext)) continue;
                // A name the library has no record of is not one of the move's copies to drop.
                if (!held.Contains(name) && !FilesRootProbe.IsRecorded(c, sha)) continue;
                var expected = folder switch
                {
                    Staging => held.Contains(name)
                        || (FilesRepository.GetBySha(c, null, sha) is { } staged && SameExt(staged, ext)
                            && !verified.Contains(Path.Combine(staged.Status == "trashed" ? Trash : LibraryLayout.Shard(sha), name))),   // start-up repair's: the row's file is not placed
                    Trash => FilesRepository.GetBySha(c, null, sha) is { } row && IsRowAt(row, ext, trashed: true),
                    _ when LibraryLayout.Shard(sha) == folder => FilesRepository.GetBySha(c, null, sha) is { } row && IsRowAt(row, ext, trashed: false),
                    _ => true,   // a store name in another shard: not one of the move's copies of a library file
                };
                if (expected) continue;
                files.Delete(st.Path);
                Trace.TraceInformation($"Move files root: '{st.Path}' is gone: its file left that place after it was copied.");
            }
        }

        static bool SameExt(FileRow row, string ext) => string.Equals(row.Ext, ext, StringComparison.OrdinalIgnoreCase);

        static bool IsRowAt(FileRow row, string ext, bool trashed) => SameExt(row, ext) && (row.Status == "trashed") == trashed;
    }

    /// <summary>
    /// Puts a verified copy of <paramref name="src"/> at <paramref name="dest"/>; false when a good copy was there already (an
    /// earlier run's). Another file under that name can only be an earlier run's copy (the target was empty, or this move's):
    /// it is replaced.
    /// </summary>
    /// <exception cref="IOException">The copy does not read back the bytes that were read; it is deleted.</exception>
    private async Task<bool> CopyVerifiedAsync(Source src, string target, string moveId, string tempDir, MoveProgress report, CancellationToken ct)
    {
        var files = _s.Files;
        var dest = Path.Combine(target, src.Relative);
        if (files.Exists(dest))
        {
            if (await IsGoodCopyAsync(src.Path, dest, ct).ConfigureAwait(false))
            {
                report.Copied(src.Size);
                return false;
            }

            RequireTarget(target, moveId);
            files.Delete(dest);
        }

        var temp = Path.Combine(tempDir, Guid.NewGuid().ToString("N"));
        try
        {
            var read = await CopyAsync(src.Path, temp, report, ct).ConfigureAwait(false);
            if (await LibraryCheck.Sha256Async(files, temp, ct).ConfigureAwait(false) != read)
                throw new IOException($"The copy of '{src.Path}' under the new files root does not read back the same bytes.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            TryDelete(temp);
            throw;
        }

        _s.Crash.Hit(CrashPoint.MoveAfterTemp);
        files.MoveAtomic(temp, dest);
        return true;
    }

    /// <summary>Copies through <see cref="IFileStore"/> (any volume) and returns the SHA-256 of the bytes read; the copy is flushed to disk.</summary>
    private async Task<Hash256> CopyAsync(string from, string to, MoveProgress report, CancellationToken ct)
    {
        var files = _s.Files;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            var source = files.OpenRead(from);
            await using (source.ConfigureAwait(false))
            {
                var dest = files.CreateNew(to);
                await using (dest.ConfigureAwait(false))
                {
                    int n;
                    while ((n = await source.ReadAsync(buffer.AsMemory(0, BufferSize), ct).ConfigureAwait(false)) > 0)
                    {
                        sha.AppendData(buffer, 0, n);
                        await dest.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                        report.Copied(n);
                    }

                    files.Flush(dest);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return Hash256.FromBytes(sha.GetHashAndReset());
    }

    /// <summary>
    /// True when <paramref name="copy"/> holds the bytes its library name says (its SHA-256 is the name's, so it is also the
    /// row's bytes and size), or else the same size and SHA-256 as <paramref name="original"/> (a file named otherwise, or
    /// an original that already did not hold the bytes of its name: the library check reports that under either root).
    /// </summary>
    private async Task<bool> IsGoodCopyAsync(string original, string copy, CancellationToken ct)
    {
        var files = _s.Files;
        if (files.Stat(copy) is not { } c) return false;
        var copySha = await LibraryCheck.Sha256Async(files, copy, ct).ConfigureAwait(false);
        // Not for a set-aside file: it is set aside because it may not hold what its name says.
        if (!IsSetAside(original) && LibraryLayout.TryParseStoreName(Path.GetFileName(copy), out var named, out _) && copySha == named) return true;
        return files.Stat(original) is { } o && o.Size == c.Size && await LibraryCheck.Sha256Async(files, original, ct).ConfigureAwait(false) == copySha;
    }

    /// <summary>The one transaction that makes <paramref name="target"/> the files root (see the class summary).</summary>
    private Task SwitchAsync(string oldRoot, string target, string? oldRootMoveId, CancellationToken ct)
    {
        var layout = _s.Layout.WithFilesRoot(target);
        _s.Files.EnsureDirectory(layout.StagingDir);
        _s.Files.EnsureDirectory(layout.TrashDir);
        return _s.Db.Writer.RunAsync((c, tx) =>
        {
            SettingsRepository.Put(c, tx, SettingsRepository.FilesRootKey, target);
            SettingsRepository.Put(c, tx, CleanupKey, oldRoot);
            if (oldRootMoveId is null) SettingsRepository.Remove(c, tx, SettingsRepository.MoveCleanupIdKey);
            else SettingsRepository.Put(c, tx, SettingsRepository.MoveCleanupIdKey, oldRootMoveId);
            SettingsRepository.Remove(c, tx, PendingKey);
            SettingsRepository.Remove(c, tx, SettingsRepository.MoveIdKey);
            FindingsRepository.MovePathsUnder(c, tx, LibraryPaths.WithSeparator(oldRoot), LibraryPaths.WithSeparator(target));
            FindingsRepository.ForgetPathsOutside(c, tx, LibraryPaths.WithSeparator(target));
            return 0;
        }, ct);
    }

    /// <summary>
    /// After the switch: deletes every owned file of <paramref name="oldRoot"/> whose copy under <paramref name="newRoot"/> is
    /// verified (after a restart also one whose bytes are accounted for elsewhere there, <see cref="IsAccountedForAsync"/>),
    /// then the emptied library folders and the old root itself when nothing else is left in it (<c>.staging</c>,
    /// <c>.trash</c> and the root only after the key is gone). An old root that cannot be reached or listed, or whose
    /// library folders are or hold links, is not taken for an empty one: the key stays, as for a kept file. Nothing is
    /// deleted when the old root is the files root or nested with it (the key goes), or when the DB's committed files root
    /// is not <paramref name="newRoot"/>. Once no old file is left the cleanup key and the <c>move_leftovers</c> finding go;
    /// otherwise (a file kept: its copy missing or other bytes, an I/O error; or a cancellation, which stops the cleanup
    /// without throwing) the key stays, the finding names the old root, and the next <see cref="ResumePendingAsync"/> tries again.
    /// </summary>
    /// <param name="verified">The relative paths this run copied and verified while holding the gate, or null after a
    /// restart: then each copy is verified again.</param>
    private async Task<MoveResult> CleanUpAsync(string oldRoot, string newRoot, HashSet<string>? verified, MoveProgress report, CancellationToken ct)
    {
        var files = _s.Files;
        if (LibraryPaths.Normalize(oldRoot) is not { } normalised || LibraryPaths.AreNested(normalised, newRoot))
        {
            // The files root itself (or a folder nested with it, or no full path): its files are the library's, not old copies.
            Trace.TraceWarning($"Move files root: the cleanup of '{oldRoot}' is dropped and nothing there is deleted: it is not an old root apart from the files root '{newRoot}'.");
            await EndCleanupAsync(null).ConfigureAwait(false);
            return MoveResult.Moved;
        }

        oldRoot = normalised;
        List<Source> old;
        try
        {
            old = Scan(oldRoot);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException || IsScanRefusal(e))
        {
            // Not "nothing left": the old copies may be all there, out of sight (perhaps the only good copy of a file).
            Trace.TraceWarning($"Move files root: the old root '{oldRoot}' could not be listed; its copies are deleted next time: {e.Message}");
            return await EndCleanupAsync(oldRoot, 0).ConfigureAwait(false);
        }

        string committed;
        using (var c = _s.Db.OpenReader()) committed = SettingsRepository.CommittedFilesRoot(c, null, _s.Layout.LibraryRoot);
        if (!LibraryPaths.SamePath(committed, newRoot))
        {
            // Copies count only under the files root the DB has committed; the key stays for a run that sees them agree.
            Trace.TraceWarning($"Move files root: nothing in '{oldRoot}' is deleted: the library's files root is '{committed}', not '{newRoot}'.");
            return await EndCleanupAsync(oldRoot, old.Count).ConfigureAwait(false);
        }

        // Old copies go only while the files under the new root are the library's (a failed proof says so).
        if (!_s.ProveFilesRoot()) return await EndCleanupAsync(oldRoot, old.Count).ConfigureAwait(false);
        // And only while the folder at the old path is the one the move left: it carries the move's id, or, having taken no
        // mark then, carries none now.
        var markedId = ReadSetting(SettingsRepository.MoveCleanupIdKey);
        bool StillTheOldRoot() => markedId is null
            ? _s.Marker(oldRoot).Verdict is MarkerVerdict.None or MarkerVerdict.Unreadable
            : IsEndOfMove(oldRoot, markedId, LibraryMarker.Source);
        if (!StillTheOldRoot())
        {
            if (old.Count == 0) return await EndCleanupAsync(null).ConfigureAwait(false);
            Trace.TraceWarning($"Move files root: nothing in '{oldRoot}' is deleted: it is not the folder the files were moved from.");
            return await EndCleanupAsync(oldRoot, old.Count).ConfigureAwait(false);
        }

        // An old root (not the library's own default folder) with stored files the library has no record of may be
        // another library's by now: then only what a row or held item names is deleted there.
        var strangers = !LibraryPaths.SamePath(oldRoot, LibraryPaths.DefaultLayout(_s.Layout.LibraryRoot).FilesRoot) && HoldsUnrecorded(old);

        var left = 0;
        for (var i = 0; i < old.Count; i++)
        {
            if (ct.IsCancellationRequested || !StillTheOldRoot())
            {
                left += old.Count - i;
                break;
            }

            var src = old[i];
            var copy = Path.Combine(newRoot, src.Relative);
            try
            {
                var good = (!strangers || IsNamedByTheLibrary(src))
                    && (verified is not null && verified.Contains(src.Relative)
                        ? files.Exists(copy)
                        : await IsGoodCopyAsync(src.Path, copy, ct).ConfigureAwait(false)
                          // A set-aside file goes only against its own copy: its bytes may be nowhere else.
                          || (!IsSetAside(src.Path) && await IsAccountedForAsync(src, newRoot, ct).ConfigureAwait(false)));
                if (good)
                {
                    await DeleteWithRetryAsync(src.Path, ct).ConfigureAwait(false);
                    _s.Crash.Hit(CrashPoint.MoveAfterDelete);
                }
                else
                {
                    left++;
                    Trace.TraceWarning($"Move files root: '{src.Path}' is kept: its copy '{copy}' is missing or holds other bytes, and nothing else accounts for its bytes.");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                left += old.Count - i;
                break;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                left++;
                Trace.TraceWarning($"Move files root: '{src.Path}' is kept for now: {e.Message}");
            }

            report.Cleaned(i + 1, old.Count);
        }

        // .staging and .trash go only after the key: while it stays they show that the old root can be reached (Scan).
        foreach (var folder in OwnedFolders)
        {
            if (folder is not (Staging or Trash)) TryRemoveEmptyFolder(Path.Combine(oldRoot, folder));
        }

        var result = await EndCleanupAsync(left == 0 ? null : oldRoot, left).ConfigureAwait(false);
        if (left == 0)
        {
            _s.Crash.Hit(CrashPoint.MoveAfterCleanupKey);
            TryRemoveEmptyFolder(Path.Combine(oldRoot, Staging));
            TryRemoveEmptyFolder(Path.Combine(oldRoot, Trash));
            if (markedId is not null && StillTheOldRoot()) LibraryMarker.Remove(files, oldRoot);   // the mark goes last
            TryRemoveEmptyFolder(oldRoot);
        }

        return result;
    }

    private bool HoldsUnrecorded(List<Source> old)
    {
        using var c = _s.Db.OpenReader();
        var held = ImportReviewRepository.StagedNames(c);
        return old.Exists(src => !IsSetAside(src.Path) && Path.GetFileName(src.Path) is var name && LibraryLayout.TryParseStoreName(name, out var sha, out _)
                                 && !held.Contains(name) && !FilesRootProbe.IsRecorded(c, sha));
    }

    // What a restore could not account for is the library's to move and clean up, whatever its name says.
    private static bool IsSetAside(string path) => Path.GetFileName(Path.GetDirectoryName(path)) == LibraryCheck.SetAsideFolder;

    private bool IsNamedByTheLibrary(Source src)
    {
        if (IsSetAside(src.Path)) return true;
        var name = Path.GetFileName(src.Path);
        using var c = _s.Db.OpenReader();
        return ImportReviewRepository.StagedNames(c).Contains(name)
               || (LibraryLayout.TryParseStoreName(name, out var sha, out _) && FilesRepository.GetBySha(c, null, sha) is not null);
    }

    // Windows refuses to delete a file that something (a virus scanner, the indexer, a late reader) still has open for a moment.
    private async Task DeleteWithRetryAsync(string path, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                _s.Files.Delete(path);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < DeleteAttempts)
            {
                await Task.Delay(DeleteRetryDelay * attempt, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// For an old file without a good copy at its own place (after a restart): true when the library has let its bytes go or
    /// holds them verified (size and SHA-256) where the DB now says, under <paramref name="newRoot"/>. Between the switch
    /// and the cleanup the library goes on at the new root: a file is trashed, restored or purged there, or start-up repair
    /// finishes or drops a staged copy. Its bytes are accounted for by the row with that SHA-256 (its file where its status
    /// says), else by the Import review item holding them (its staged copy), else, with neither and for a file named after
    /// those bytes, by a purge (<c>known_hashes</c> says <c>deleted</c>). A staged file whose own review item names it
    /// stays: its copy is missing, so it may be the only one. Anything else stays too: no bytes nothing accounts for are deleted.
    /// </summary>
    private async Task<bool> IsAccountedForAsync(Source src, string newRoot, CancellationToken ct)
    {
        var files = _s.Files;
        var layout = _s.Layout.WithFilesRoot(newRoot);
        var name = Path.GetFileName(src.Path);
        using var c = _s.Db.OpenReader();
        if (Path.GetDirectoryName(src.Relative) == Staging && ImportReviewRepository.StagedNames(c).Contains(name)) return false;
        var sha = await LibraryCheck.Sha256Async(files, src.Path, ct).ConfigureAwait(false);
        string at;
        if (FilesRepository.GetBySha(c, null, sha) is { } row)
            at = row.Status == "trashed" ? layout.TrashPath(row.Sha256, row.Ext) : layout.StoredPath(row.Sha256, row.Ext);
        else if (ImportReviewRepository.HeldStagedName(c, null, sha.ToArray()) is { } staged)
            at = Path.Combine(layout.StagingDir, staged);
        else
            return LibraryLayout.TryParseStoreName(name, out var named, out _) && named == sha   // the library's own copy of them
                   && KnownHashesRepository.Get(c, null, HashAlgo.Sha256, sha.ToArray()) is { Status: KnownHashStatus.Deleted };

        return files.Stat(at) is { } st && st.Size == src.Size && await LibraryCheck.Sha256Async(files, at, ct).ConfigureAwait(false) == sha;
    }

    /// <summary>
    /// Records how a cleanup ended, whatever the caller's token says (the switch has committed): with
    /// <paramref name="leftIn"/> null the key and the <c>move_leftovers</c> finding go; else both name that root.
    /// </summary>
    private async Task<MoveResult> EndCleanupAsync(string? leftIn, int left = 0)
    {
        var now = _s.Clock.NowMs;
        await _s.Db.Writer.RunAsync((c, tx) =>
        {
            if (leftIn is null)
            {
                SettingsRepository.Remove(c, tx, CleanupKey);
                SettingsRepository.Remove(c, tx, SettingsRepository.MoveCleanupIdKey);
            }
            FindingsRepository.SetLibrary(c, tx, LeftoversFinding, leftIn, now);
            return 0;
        }, CancellationToken.None).ConfigureAwait(false);
        return leftIn is null ? MoveResult.Moved : new MoveResult(MoveOutcome.MovedCleanupPending, left, leftIn);
    }

    /// <summary>
    /// The files in the owned folders of <paramref name="root"/>, folder by folder, each in name order. Never takes a folder
    /// it cannot see for an empty one: a root that cannot be reached (<see cref="LibraryPaths.CanReachFilesRoot"/>), a
    /// folder that cannot be listed, or an owned folder that is or holds a link (to a file or a folder)
    /// stops the scan.
    /// </summary>
    /// <exception cref="MoveRefusedException"><see cref="UnreachableRoot"/> or <see cref="LinkedFiles"/>.</exception>
    /// <exception cref="IOException">Or <see cref="UnauthorizedAccessException"/>: the root or a folder exists but cannot be listed.</exception>
    private List<Source> Scan(string root)
    {
        var files = _s.Files;
        if (!LibraryPaths.CanReachFilesRoot(files, root)) throw new MoveRefusedException(UnreachableRoot);
        var list = new List<Source>();
        foreach (var folder in OwnedFolders)
        {
            var dir = Path.Combine(root, folder);
            // A folder link's files live elsewhere (the listing follows it): not the library's to copy, nor to delete after.
            if (files.IsLink(dir)) throw new MoveRefusedException(LinkedFiles);
            var listed = files.Enumerate(dir).OrderBy(st => st.Path, StringComparer.Ordinal).ToList();
            var names = listed.Select(st => Path.GetFileName(st.Path)).ToHashSet(StringComparer.Ordinal);
            // An entry the file listing skipped (a folder, or a link) that is a link: a link to a file or a folder.
            if (files.EnumerateEntries(dir).Any(e => !names.Contains(Path.GetFileName(e)) && files.IsLink(e)))
                throw new MoveRefusedException(LinkedFiles);
            foreach (var st in listed) list.Add(new Source(Path.Combine(folder, Path.GetFileName(st.Path)), st.Path, st.Size));
        }

        return list;
    }

    /// <summary>True for the refusals <see cref="Scan"/> throws.</summary>
    private static bool IsScanRefusal(Exception e) => e is MoveRefusedException { Message: UnreachableRoot or LinkedFiles };

    // Only empty folders go; IFileStore covers files, and no file is deleted here.
    private static void TryRemoveEmptyFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Move files root: the empty folder '{folder}' stays: {e.Message}");
        }
    }

    private void TryDelete(string path)
    {
        try
        {
            if (_s.Files.Exists(path)) _s.Files.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Move files root: '{path}' stays; the next run removes it: {e.Message}");
        }
    }

    private string? ReadSetting(string key)
    {
        using var c = _s.Db.OpenReader();
        return SettingsRepository.Read(c, null, key);
    }

    /// <summary>A file in an owned folder: its path relative to the files root, its full path and its size.</summary>
    private sealed record Source(string Relative, string Path, long Size);

    /// <summary>
    /// Progress that only rises and ends at 1: the copy takes the first <c>copyShare</c> by bytes, deleting the old copies the
    /// rest by files. Reports closer than 0.1% are dropped. Used by one move at a time, so not thread-safe.
    /// </summary>
    private sealed class MoveProgress(IProgress<double> target, double copyShare)
    {
        private const double MinStep = 0.001;
        private double _last = -1;
        private long _total;
        private long _done;

        public void AddTotal(long bytes) => _total += bytes;

        public void Copied(long bytes)
        {
            _done += bytes;
            Report(copyShare * (_total == 0 ? 1 : Math.Min(1, (double)_done / _total)));
        }

        public void Cleaned(int files, int of) => Report(copyShare + (1 - copyShare) * files / of);

        public void Finish() => Report(1);

        private void Report(double value)
        {
            if (value <= _last || (value < 1 && value - _last < MinStep)) return;
            _last = value;
            target.Report(value);
        }
    }

    private sealed class NoProgress : IProgress<double>
    {
        public static readonly NoProgress Instance = new();

        public void Report(double value)
        {
        }
    }
}
