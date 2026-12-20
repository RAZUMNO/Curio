using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;
using TagSystem.Core.Files;

namespace TagSystem.Media.Platform;

/// <summary>
/// Sends a file to the Windows Recycle Bin and never deletes it permanently (ST-M1-3). One <c>IFileOperation</c> per file on
/// a dedicated STA thread, with no UI and <c>FOFX_RECYCLEONDELETE</c>. That flag does not make the shell fail rather than
/// delete when the file cannot go to the bin, so two guards keep the original, each answering with the cause:
/// <list type="bullet">
/// <item>Pre-checks, before the shell is asked: the volume's answer to <c>SHQueryRecycleBinW</c> (cached per volume root
/// for <see cref="VolumeAnswerTtlMs"/>; no answer, a UNC or device path: <see cref="RecycleResult.NoRecycleBin"/>), and the
/// Recycle Bin settings for the volume (<see cref="SettingsVerdict(string)"/>, <see cref="RecycleBinSettings"/>): the bin
/// turned off by Group Policy or by this user (<see cref="RecycleResult.RecycleBinOff"/>), the file larger than the bin
/// (<see cref="RecycleResult.TooBigForRecycleBin"/>), or that question unanswerable (<see cref="RecycleResult.SizeUnknown"/>).
/// <c>SHQueryRecycleBinW</c> shows none of these.</item>
/// <item>A progress sink, which cancels any delete that the shell announces without <c>TSF_DELETE_RECYCLE_IF_POSSIBLE</c>.
/// It covers a path without a Recycle Bin and a bin that is turned off (Windows CI). The cancelled delete answers
/// <see cref="RecycleResult.RecycleBinOff"/> when the volume's settings now say its bin is off, else
/// <see cref="RecycleResult.NoRecycleBin"/> (<see cref="RecycleBinSettings.RefusedResult"/>).</item>
/// </list>
/// The sink does not cover a file too big for the bin: Windows CI showed that the shell announces that delete as a recycle
/// and then deletes the file permanently. Such a file is kept only by the settings pre-check, which judges it against the
/// bin's size: the size policy's share of the volume, else the bin's <c>MaxCapacity</c>, else 5% of the volume's total size
/// (no more than Windows' default on any version we target). When the file's size, or the volume's with only that default
/// left, cannot be read, or a settings key cannot be read, the file is kept too (size unknown). A file that is gone
/// without having gone to the bin is reported as <see cref="RecycleResult.DeletedPermanently"/> and traced as an error. Unexpected errors are traced and end
/// <see cref="RecycleResult.Failed"/>; this class never throws for them. NativeAOT-safe: source-generated COM,
/// <c>LibraryImport</c> and <c>Microsoft.Win32.Registry</c> only.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsRecycleBin : IRecycleBin
{
    // Values from the Windows SDK 10.0.26100.0 headers (shellapi.h, ShObjIdl_core.h, objbase.h, combaseapi.h).
    private const uint FofNoUi = 0x0614;                     // FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_NOCONFIRMMKDIR
    private const uint FofAllowUndo = 0x0040;
    private const uint FofxRecycleOnDelete = 0x0008_0000;
    private const uint FofxEarlyFailure = 0x0010_0000;
    private const uint TsfDeleteRecycleIfPossible = 0x80;    // _TRANSFER_SOURCE_FLAGS
    private const int SOk = 0;
    private const int HrCancelled = unchecked((int)0x800704C7);   // HRESULT_FROM_WIN32(ERROR_CANCELLED)
    private const uint CoinitApartmentThreaded = 0x2;
    private const uint ClsctxInprocServer = 0x1;
    private const int MaxPath = 260;
    private const uint VolumeGuidPathChars = 50;             // \\?\Volume{GUID}\ and its NUL, as GetVolumeNameForVolumeMountPointW documents

    private static readonly Guid ClsidFileOperation = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    private static readonly Guid IidFileOperation = new("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8");
    private static readonly Guid IidShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    private static readonly StrategyBasedComWrappers Wrappers = new();

    /// <summary>
    /// How long the answer of <c>SHQueryRecycleBinW</c> is kept per volume root: it sums the whole bin, which can take seconds
    /// on a large one, and an import batch recycles one original per file.
    /// </summary>
    internal const long VolumeAnswerTtlMs = 60_000;

    private readonly RecycleBinVolumeCache _volumes = new(QueryRecycleBin, () => Environment.TickCount64, VolumeAnswerTtlMs);

    /// <summary>
    /// <see cref="RecycleVolumeState.NoRecycleBin"/> for a UNC or device path, or a drive whose Recycle Bin does not answer
    /// <c>SHQueryRecycleBinW</c> (asked at most once per <see cref="VolumeAnswerTtlMs"/> per drive); else what this user's
    /// settings and Group Policy say (<see cref="RecycleBinSettings.JudgeVolume"/>): turned off, available, or unknown when
    /// they cannot be read. Never throws.
    /// </summary>
    public RecycleVolumeState ProbeVolume(string path) => Probe(path, _volumes.CanRecycle);

    public RecycleResult TryRecycle(string path)
    {
        if (FullPathIfVolumeAnswers(path, _volumes.CanRecycle) is not { } full) return RecycleResult.NoRecycleBin;
        var verdict = SettingsVerdict(full);
        if (RecycleBinSettings.KeptFor(verdict) is { } kept)
        {
            var why = verdict switch
            {
                RecycleBinSettingsVerdict.BinTurnedOff => "its volume's Recycle Bin is turned off",
                RecycleBinSettingsVerdict.FileTooBig => "it is larger than its volume's Recycle Bin",
                _ => "whether it fits its volume's Recycle Bin cannot be told",
            };
            Trace.TraceInformation($"Recycle Bin: '{full}' is kept, not recycled: {why}.");
            return kept;
        }

        return RecycleWithoutPreChecks(full);
    }

    /// <summary>
    /// What the Recycle Bin settings for the volume of <paramref name="fullPath"/> (Group Policy and this user's) say about
    /// recycling that file (<see cref="RecycleBinSettings"/>). Read on every call: they can change while the app runs.
    /// Never throws. A volume without a GUID, or a settings or policy key that cannot be read (traced), leaves the bin
    /// taken to be on (the progress sink's guard still cancels a delete on a bin that is turned off) but its size unknown.
    /// When the size question cannot be answered, the file's size or the volume's (needed for the default share) cannot be
    /// read, or a key could not be read, the verdict is <see cref="RecycleBinSettingsVerdict.SizeUnknown"/> and the
    /// original is kept: the sink does not see the shell deleting a file too big for the bin.
    /// </summary>
    internal static RecycleBinSettingsVerdict SettingsVerdict(string fullPath)
    {
        try
        {
            var mount = VolumeMountPoint(fullPath);
            var (nukeOnDelete, maxCapacityMb, volumeUnreadable) = ReadSettings(fullPath, mount);
            var volumeSize = mount is null ? null : VolumeSize(mount);
            var (policies, policiesUnreadable) = ReadPolicies();
            return RecycleBinSettings.Judge(
                nukeOnDelete, maxCapacityMb, FileSize(fullPath), volumeSize, policies, volumeUnreadable || policiesUnreadable);
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Recycle Bin: the Recycle Bin settings for '{fullPath}' could not be checked: {e.Message}");
            return RecycleBinSettingsVerdict.SizeUnknown;
        }
    }

    // ProbeVolume, with the volume's SHQueryRecycleBinW answer from volumeAnswers (the cache, or a fresh query).
    private static RecycleVolumeState Probe(string path, Func<string, bool> volumeAnswers)
    {
        if (FullPathIfVolumeAnswers(path, volumeAnswers) is not { } full) return RecycleVolumeState.NoRecycleBin;
        try
        {
            var (nukeOnDelete, _, volumeUnreadable) = ReadSettings(full, VolumeMountPoint(full));
            var (policies, policiesUnreadable) = ReadPolicies();
            return RecycleBinSettings.JudgeVolume(nukeOnDelete, policies, volumeUnreadable || policiesUnreadable);
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Recycle Bin: the Recycle Bin settings for '{full}' could not be checked: {e.Message}");
            return RecycleVolumeState.Unknown;
        }
    }

    // The volume's NukeOnDelete and MaxCapacity as the registry holds them; (null, null, true) when they cannot be read (traced).
    private static (object? NukeOnDelete, object? MaxCapacityMb, bool Unreadable) ReadSettings(string fullPath, string? mount)
    {
        var keyName = mount is null ? null : VolumeKeyName(mount);
        if (keyName is null)
        {
            Trace.TraceWarning($"Recycle Bin: Windows names no volume GUID for '{fullPath}', so its Recycle Bin settings are not read.");
            return (null, null, true);
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"{RecycleBinSettings.VolumesKey}\{keyName}");
            return (key?.GetValue(RecycleBinSettings.NukeOnDeleteValue), key?.GetValue(RecycleBinSettings.MaxCapacityValue), false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            Trace.TraceWarning($"Recycle Bin: the Recycle Bin settings for '{fullPath}' could not be read: {e.Message}");
            return (null, null, true);
        }
    }

    // The Recycle Bin policies in HKLM and HKCU as the registry holds them; Unreadable when either hive's key failed.
    private static (RecycleBinPolicies Policies, bool Unreadable) ReadPolicies()
    {
        var (machineNoRecycleFiles, machineRecycleBinSize, machineUnreadable) = ReadPolicyValues(Registry.LocalMachine);
        var (userNoRecycleFiles, userRecycleBinSize, userUnreadable) = ReadPolicyValues(Registry.CurrentUser);
        var policies = new RecycleBinPolicies
        {
            MachineNoRecycleFiles = machineNoRecycleFiles,
            UserNoRecycleFiles = userNoRecycleFiles,
            MachineRecycleBinSize = machineRecycleBinSize,
            UserRecycleBinSize = userRecycleBinSize,
        };
        return (policies, machineUnreadable || userUnreadable);
    }

    // One hive's NoRecycleFiles and RecycleBinSize policies; (null, null, true) when they cannot be read (traced).
    private static (object? NoRecycleFiles, object? RecycleBinSize, bool Unreadable) ReadPolicyValues(RegistryKey hive)
    {
        try
        {
            using var key = hive.OpenSubKey(RecycleBinSettings.PoliciesKey);
            return (key?.GetValue(RecycleBinSettings.NoRecycleFilesValue), key?.GetValue(RecycleBinSettings.RecycleBinSizeValue), false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            Trace.TraceWarning($"Recycle Bin: the Recycle Bin policies in {hive.Name} could not be read: {e.Message}");
            return (null, null, true);
        }
    }

    private static long? FileSize(string fullPath)
    {
        try
        {
            return new FileInfo(fullPath).Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// The mount point of the volume that holds <paramref name="fullPath"/> (<c>GetVolumePathNameW</c>, so a volume mounted
    /// in a folder counts as itself), with a trailing backslash; null when Windows names none.
    /// </summary>
    private static unsafe string? VolumeMountPoint(string fullPath)
    {
        // The mount point is the path itself or a prefix of it, with a trailing backslash.
        var mountPoint = new char[Math.Max(fullPath.Length, MaxPath) + 2];
        fixed (char* m = mountPoint)
        {
            return GetVolumePathNameW(fullPath, m, (uint)mountPoint.Length) ? new string(m) : null;
        }
    }

    /// <summary>
    /// The name of the settings key (<c>{GUID}</c>) of the volume mounted at <paramref name="mountPoint"/>, from its GUID path
    /// (<c>GetVolumeNameForVolumeMountPointW</c>); null when Windows names none.
    /// </summary>
    private static unsafe string? VolumeKeyName(string mountPoint)
    {
        var volume = stackalloc char[(int)VolumeGuidPathChars];
        if (!GetVolumeNameForVolumeMountPointW(mountPoint, volume, VolumeGuidPathChars)) return null;
        return RecycleBinSettings.VolumeKeyName(new string(volume));
    }

    /// <summary>
    /// The total size in bytes of the volume mounted at <paramref name="mountPoint"/> (<c>GetDiskFreeSpaceExW</c>); null when
    /// Windows does not answer. Under a disk quota it is this user's share, which only lowers the default bin size.
    /// </summary>
    internal static long? VolumeSize(string mountPoint) =>
        GetDiskFreeSpaceExW(mountPoint, out _, out var total, out _) ? (long)Math.Min(total, long.MaxValue) : null;

    /// <summary>
    /// The full path when it is on a drive whose Recycle Bin answers <c>SHQueryRecycleBinW</c> (<paramref name="volumeAnswers"/>,
    /// asked with the drive root); null for any other path, UNC and device paths included.
    /// </summary>
    private static string? FullPathIfVolumeAnswers(string path, Func<string, bool> volumeAnswers)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return null;   // UNC and device paths
        return volumeAnswers(root) ? full : null;
    }

    /// <summary>
    /// The <c>IFileOperation</c> path of <see cref="TryRecycle"/> without its pre-checks (the volume's answer and the Recycle
    /// Bin settings), so a test can see what the shell and the sink's guard do where the shell would delete permanently
    /// (ST-M1-3). <paramref name="fullPath"/> must be a full path.
    /// </summary>
    internal static RecycleResult RecycleWithoutPreChecks(string fullPath)
    {
        var result = RecycleResult.Failed;
        var thread = new Thread(() => result = RecycleOnSta(fullPath)) { IsBackground = true, Name = "Recycle Bin" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    private static bool QueryRecycleBin(string root)
    {
        var info = new ShQueryRbInfo { CbSize = (uint)Marshal.SizeOf<ShQueryRbInfo>() };
        return SHQueryRecycleBinW(root, ref info) == SOk;
    }

    // The thread's whole body: nothing may escape it (an unhandled exception on a thread ends the process).
    private static RecycleResult RecycleOnSta(string path)
    {
        try
        {
            // S_FALSE when the runtime has already made this an STA thread; either way it is balanced by CoUninitialize.
            var hr = CoInitializeEx(0, CoinitApartmentThreaded);
            if (hr < 0) return Fail(hr, "CoInitializeEx", path);
            try
            {
                return Recycle(path);
            }
            finally
            {
                CoUninitialize();
            }
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Recycle Bin: recycling '{path}' failed, the file is kept: {e}");
            return RecycleResult.Failed;
        }
    }

    private static RecycleResult Recycle(string path)
    {
        var hr = SHCreateItemFromParsingName(path, 0, IidShellItem, out var item);
        if (hr < 0) return Fail(hr, "SHCreateItemFromParsingName", path);
        try
        {
            hr = CoCreateInstance(ClsidFileOperation, 0, ClsctxInprocServer, IidFileOperation, out var opPtr);
            if (hr < 0) return Fail(hr, "CoCreateInstance(FileOperation)", path);
            var op = (IFileOperation)Wrappers.GetOrCreateObjectForComInstance(opPtr, CreateObjectFlags.UniqueInstance);
            Marshal.Release(opPtr);   // the wrapper holds its own reference
            try
            {
                return Delete(op, item, path);
            }
            finally
            {
                ((ComObject)(object)op).FinalRelease();   // on this thread, before CoUninitialize
            }
        }
        finally
        {
            Marshal.Release(item);
        }
    }

    private static RecycleResult Delete(IFileOperation op, nint item, string path)
    {
        var hr = op.SetOperationFlags(FofNoUi | FofAllowUndo | FofxRecycleOnDelete | FofxEarlyFailure);
        if (hr < 0) return Fail(hr, "IFileOperation.SetOperationFlags", path);
        var sink = new GuardSink();
        hr = op.Advise(sink, out var cookie);
        if (hr < 0) return Fail(hr, "IFileOperation.Advise", path);
        try
        {
            hr = op.DeleteItem(item, 0);
            if (hr < 0) return Fail(hr, "IFileOperation.DeleteItem", path);
            hr = op.PerformOperations();
        }
        finally
        {
            _ = op.Unadvise(cookie);
        }

        // The operation ran: whatever it reported, a file that is gone without having gone to the bin is said so.
        if (sink.DeletedPermanently) return ReportPermanentDelete(path, "the shell reported a delete with no item in the Recycle Bin");
        var result = Outcome(op, sink, hr, path);
        if (result == RecycleResult.Recycled || Path.Exists(path)) return result;
        if (sink.Recycled)
        {
            Trace.TraceWarning($"Recycle Bin: '{path}' is in the Recycle Bin although the operation reported a failure.");
            return RecycleResult.Recycled;
        }

        return ReportPermanentDelete(path, $"it is gone after a recycle that ended {result}");
    }

    // What the operation reported; Delete then checks whether the file is still there.
    private static RecycleResult Outcome(IFileOperation op, GuardSink sink, int hr, string path)
    {
        // The sink cancelled the delete: named by what the volume's bin can do now (asked afresh, past any cached answer).
        if (sink.RefusedPermanentDelete) return RecycleBinSettings.RefusedResult(Probe(path, QueryRecycleBin));
        if (hr < 0)
        {
            Trace.TraceWarning($"Recycle Bin: IFileOperation.PerformOperations failed with 0x{hr:X8} for '{path}'.");
            return RecycleResult.Failed;
        }

        if (op.GetAnyOperationsAborted(out var aborted) < 0 || aborted != 0 || !sink.Recycled)
        {
            Trace.TraceWarning($"Recycle Bin: recycling '{path}' did not complete.");
            return RecycleResult.Failed;
        }

        return RecycleResult.Recycled;
    }

    private static RecycleResult ReportPermanentDelete(string path, string why)
    {
        Trace.TraceError($"Recycle Bin: '{path}' was deleted permanently instead of going to the Recycle Bin (ST-M1-3): {why}.");
        return RecycleResult.DeletedPermanently;
    }

    private static RecycleResult Fail(int hr, string call, string path)
    {
        Trace.TraceWarning($"Recycle Bin: {call} failed with 0x{hr:X8} for '{path}', the file is kept.");
        return RecycleResult.Failed;
    }

    /// <summary>
    /// Cancels a delete that would not go to the Recycle Bin, and records how the delete ended. Interface pointers and
    /// strings it does not read stay raw pointers (no marshalling).
    /// </summary>
    [GeneratedComClass]
    private sealed partial class GuardSink : IFileOperationProgressSink
    {
        public bool RefusedPermanentDelete { get; private set; }
        public bool Recycled { get; private set; }
        public bool DeletedPermanently { get; private set; }

        public int PreDeleteItem(uint dwFlags, nint psiItem)
        {
            if ((dwFlags & TsfDeleteRecycleIfPossible) != 0) return SOk;
            RefusedPermanentDelete = true;
            return HrCancelled;
        }

        public int PostDeleteItem(uint dwFlags, nint psiItem, int hrDelete, nint psiNewlyCreated)
        {
            // psiNewlyCreated is the item now in the Recycle Bin; null after a permanent delete.
            if (hrDelete >= 0 && psiNewlyCreated != 0) Recycled = true;
            else if (hrDelete >= 0) DeletedPermanently = true;
            return SOk;
        }

        public int StartOperations() => SOk;
        public int FinishOperations(int hrResult) => SOk;
        public int PreRenameItem(uint dwFlags, nint psiItem, nint pszNewName) => SOk;
        public int PostRenameItem(uint dwFlags, nint psiItem, nint pszNewName, int hrRename, nint psiNewlyCreated) => SOk;
        public int PreMoveItem(uint dwFlags, nint psiItem, nint psiDestinationFolder, nint pszNewName) => SOk;
        public int PostMoveItem(uint dwFlags, nint psiItem, nint psiDestinationFolder, nint pszNewName, int hrMove, nint psiNewlyCreated) => SOk;
        public int PreCopyItem(uint dwFlags, nint psiItem, nint psiDestinationFolder, nint pszNewName) => SOk;
        public int PostCopyItem(uint dwFlags, nint psiItem, nint psiDestinationFolder, nint pszNewName, int hrCopy, nint psiNewlyCreated) => SOk;
        public int PreNewItem(uint dwFlags, nint psiDestinationFolder, nint pszNewName) => SOk;
        public int PostNewItem(uint dwFlags, nint psiDestinationFolder, nint pszNewName, nint pszTemplateName, uint dwFileAttributes, int hrNew, nint psiNewItem) => SOk;
        public int UpdateProgress(uint iWorkTotal, uint iWorkSoFar) => SOk;
        public int ResetTimer() => SOk;
        public int PauseTimer() => SOk;
        public int ResumeTimer() => SOk;
    }

    /// <summary>
    /// <c>IFileOperationProgressSink</c>: members in the vtable order of ShObjIdl_core.h (SDK 10.0.26100.0), after IUnknown.
    /// <c>IShellItem*</c> and <c>LPCWSTR</c> parameters are <see cref="nint"/>.
    /// </summary>
    [GeneratedComInterface]
    [Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2")]
    internal partial interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hrResult);
        [PreserveSig] int PreRenameItem(uint dwFlags, nint psiItem, nint pszNewName);
        [PreserveSig] int PostRenameItem(uint dwFlags, nint psiItem, nint pszNewName, int hrRename, nint psiNewlyCreated);
        [PreserveSig] int PreMoveItem(uint dwFlags, nint psiItem, nint psiDestinationFolder, nint pszNewName);
        [PreserveSig] int PostMoveItem(uint dwFlags, nint psiItem, nint psiDestinationFolder, nint pszNewName, int hrMove, nint psiNewlyCreated);
        [PreserveSig] int PreCopyItem(uint dwFlags, nint psiItem, nint psiDestinationFolder, nint pszNewName);
        [PreserveSig] int PostCopyItem(uint dwFlags, nint psiItem, nint psiDestinationFolder, nint pszNewName, int hrCopy, nint psiNewlyCreated);
        [PreserveSig] int PreDeleteItem(uint dwFlags, nint psiItem);
        [PreserveSig] int PostDeleteItem(uint dwFlags, nint psiItem, int hrDelete, nint psiNewlyCreated);
        [PreserveSig] int PreNewItem(uint dwFlags, nint psiDestinationFolder, nint pszNewName);
        [PreserveSig] int PostNewItem(uint dwFlags, nint psiDestinationFolder, nint pszNewName, nint pszTemplateName, uint dwFileAttributes, int hrNew, nint psiNewItem);
        [PreserveSig] int UpdateProgress(uint iWorkTotal, uint iWorkSoFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    /// <summary>
    /// <c>IFileOperation</c>: all 20 members in the vtable order of ShObjIdl_core.h (SDK 10.0.26100.0), after IUnknown. Only
    /// Advise, Unadvise, SetOperationFlags, DeleteItem, PerformOperations and GetAnyOperationsAborted are called; the rest
    /// hold their slots, with raw pointers for their interface and string parameters.
    /// </summary>
    [GeneratedComInterface]
    [Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8")]
    internal partial interface IFileOperation
    {
        [PreserveSig] int Advise(IFileOperationProgressSink pfops, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetOperationFlags(uint dwOperationFlags);
        [PreserveSig] int SetProgressMessage(nint pszMessage);
        [PreserveSig] int SetProgressDialog(nint popd);
        [PreserveSig] int SetProperties(nint pproparray);
        [PreserveSig] int SetOwnerWindow(nint hwndOwner);
        [PreserveSig] int ApplyPropertiesToItem(nint psiItem);
        [PreserveSig] int ApplyPropertiesToItems(nint punkItems);
        [PreserveSig] int RenameItem(nint psiItem, nint pszNewName, nint pfopsItem);
        [PreserveSig] int RenameItems(nint pUnkItems, nint pszNewName);
        [PreserveSig] int MoveItem(nint psiItem, nint psiDestinationFolder, nint pszNewName, nint pfopsItem);
        [PreserveSig] int MoveItems(nint punkItems, nint psiDestinationFolder);
        [PreserveSig] int CopyItem(nint psiItem, nint psiDestinationFolder, nint pszCopyName, nint pfopsItem);
        [PreserveSig] int CopyItems(nint punkItems, nint psiDestinationFolder);
        [PreserveSig] int DeleteItem(nint psiItem, nint pfopsItem);
        [PreserveSig] int DeleteItems(nint punkItems);
        [PreserveSig] int NewItem(nint psiDestinationFolder, uint dwFileAttributes, nint pszName, nint pszTemplateName, nint pfopsItem);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted(out int pfAnyOperationsAborted);
    }

    /// <summary>
    /// SHQUERYRBINFO. shellapi.h packs it to 1 byte only on 32-bit Windows; on 64-bit it has natural alignment (24 bytes),
    /// which this sequential layout matches. In a 32-bit process the size differs, the query fails, and nothing is recycled.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ShQueryRbInfo
    {
        public uint CbSize;
        public long I64Size;
        public long I64NumItems;
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHQueryRecycleBinW(string pszRootPath, ref ShQueryRbInfo pSHQueryRBInfo);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string pszPath, nint pbc, in Guid riid, out nint ppv);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid rclsid, nint pUnkOuter, uint dwClsContext, in Guid riid, out nint ppv);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetVolumePathNameW(string lpszFileName, char* lpszVolumePathName, uint cchBufferLength);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetVolumeNameForVolumeMountPointW(string lpszVolumeMountPoint, char* lpszVolumeName, uint cchBufferLength);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceExW(
        string lpDirectoryName, out ulong lpFreeBytesAvailableToCaller, out ulong lpTotalNumberOfBytes, out ulong lpTotalNumberOfFreeBytes);

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint pvReserved, uint dwCoInit);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();
}
