using Microsoft.Data.Sqlite;

namespace TagSystem.Data.Import;

/// <summary>Recognises "the disk is full" across Windows, Linux and SQLite (spec §9.1).</summary>
public static class DiskFull
{
    /// <summary>Free space kept beyond each copy so SQLite and Windows keep working.</summary>
    public const long ReserveBytes = 256L * 1024 * 1024;

    private const int ErrorDiskFull = unchecked((int)0x80070070);        // HRESULT_FROM_WIN32(ERROR_DISK_FULL)
    private const int ErrorHandleDiskFull = unchecked((int)0x80070027);  // HRESULT_FROM_WIN32(ERROR_HANDLE_DISK_FULL)
    private const int Enospc = 28;                                       // .NET on Unix puts the raw errno in HResult
    private const int SqliteFull = 13;                                   // SQLITE_FULL

    public static bool Is(Exception e) => e switch
    {
        SqliteException s => s.SqliteErrorCode == SqliteFull,
        IOException io => io.HResult is ErrorDiskFull or ErrorHandleDiskFull or Enospc,
        _ => false,
    };
}
