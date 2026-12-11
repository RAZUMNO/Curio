using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using TagSystem.Core.Files;

namespace TagSystem.Media.Platform;

/// <summary>
/// Sends a file to the Windows Recycle Bin and never deletes it permanently (ST-M1-3). One <c>IFileOperation</c> per file on
/// a dedicated STA thread, with no UI and <c>FOFX_RECYCLEONDELETE</c>. Microsoft's documentation does not promise that this
/// flag fails rather than deletes when the volume cannot recycle, so a progress sink is the guard: it cancels any delete
/// that the shell announces without <c>TSF_DELETE_RECYCLE_IF_POSSIBLE</c>, and the result is then
/// <see cref="RecycleResult.NoRecycleBin"/>. The sink is the real safety; the volume pre-check
/// (<see cref="CanRecycleVolume"/>, cached per volume root for <see cref="VolumeAnswerTtlMs"/>) only answers NoRecycleBin
/// early. A file that is gone without having gone to the bin is reported as <see cref="RecycleResult.DeletedPermanently"/>
/// and traced as an error (it should never happen). Unexpected errors are traced and end <see cref="RecycleResult.Failed"/>;
/// this class never throws for them. NativeAOT-safe: source-generated COM and <c>LibraryImport</c> only.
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
    /// True when the path is on a drive whose Recycle Bin answers <c>SHQueryRecycleBinW</c> (asked at most once per
    /// <see cref="VolumeAnswerTtlMs"/> per drive); UNC paths never are.
    /// </summary>
    public bool CanRecycleVolume(string path)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return false;   // UNC and device paths
        return _volumes.CanRecycle(root);
    }

    public RecycleResult TryRecycle(string path) =>
        CanRecycleVolume(path) ? RecycleWithoutVolumeCheck(Path.GetFullPath(path)) : RecycleResult.NoRecycleBin;

    /// <summary>
    /// The <c>IFileOperation</c> path of <see cref="TryRecycle"/> without the volume pre-check, so a test can reach the
    /// sink's guard on a path that has no Recycle Bin (ST-M1-3). <paramref name="fullPath"/> must be a full path.
    /// </summary>
    internal static RecycleResult RecycleWithoutVolumeCheck(string fullPath)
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
        if (sink.RefusedPermanentDelete) return RecycleResult.NoRecycleBin;   // the sink cancelled the delete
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

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint pvReserved, uint dwCoInit);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();
}
