namespace TagSystem.Media.Platform;

/// <summary>What this user's Recycle Bin settings for a volume say about recycling one file there.</summary>
internal enum RecycleBinSettingsVerdict
{
    /// <summary>The settings allow it, or they are absent or unreadable: the shell, and the progress sink's guard, decide.</summary>
    MayRecycle,

    /// <summary>"Don't move files to the Recycle Bin" is on for the volume (<c>NukeOnDelete</c>).</summary>
    BinTurnedOff,

    /// <summary>The file is larger than the volume's Recycle Bin may hold (<c>MaxCapacity</c>).</summary>
    FileTooBig,
}

/// <summary>
/// The decision behind <see cref="WindowsRecycleBin"/>'s settings check (ST-M1-3), pure so that it runs and is tested on
/// every OS. Windows keeps each volume's Recycle Bin settings under HKCU <see cref="VolumesKey"/><c>\{volume GUID}</c>:
/// <see cref="NukeOnDeleteValue"/> (DWORD; non-zero deletes instead of recycling) and <see cref="MaxCapacityValue"/> (DWORD;
/// the bin's size in MB). For either, the shell answers <c>SHQueryRecycleBinW</c> as usual, and a delete would be permanent.
/// An absent value is the default: recycling is on, and the default size is a share of the volume, so only an explicit
/// MaxCapacity counts. A value that is not a DWORD, or a file size that could not be read, is unknown and is not a reason
/// to keep the file: the progress sink's guard still stands between it and a permanent delete.
/// </summary>
internal static class RecycleBinSettings
{
    public const string VolumesKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume";
    public const string NukeOnDeleteValue = "NukeOnDelete";
    public const string MaxCapacityValue = "MaxCapacity";

    private const long BytesPerMb = 1024 * 1024;
    private const string VolumeGuidPathPrefix = @"\\?\Volume";

    /// <param name="nukeOnDelete">The volume's <c>NukeOnDelete</c> as <c>RegistryKey.GetValue</c> returns it (a DWORD is an <see cref="int"/>).</param>
    /// <param name="maxCapacityMb">The volume's <c>MaxCapacity</c>, the same way.</param>
    /// <param name="fileSize">The file's size in bytes; null when it could not be read.</param>
    public static RecycleBinSettingsVerdict Judge(object? nukeOnDelete, object? maxCapacityMb, long? fileSize)
    {
        if (nukeOnDelete is int nuke && nuke != 0) return RecycleBinSettingsVerdict.BinTurnedOff;

        // A DWORD is unsigned: (uint) keeps 0xFFFFFFFF a size, and the long product cannot overflow.
        if (maxCapacityMb is int mb && fileSize is long size && size > (uint)mb * BytesPerMb) return RecycleBinSettingsVerdict.FileTooBig;
        return RecycleBinSettingsVerdict.MayRecycle;
    }

    /// <summary>
    /// The name of a volume's settings key, <c>{GUID}</c>, from its volume GUID path as
    /// <c>GetVolumeNameForVolumeMountPointW</c> returns it (<c>\\?\Volume{GUID}\</c>); null for anything else.
    /// </summary>
    public static string? VolumeKeyName(string volumeGuidPath)
    {
        var path = volumeGuidPath.EndsWith('\\') ? volumeGuidPath[..^1] : volumeGuidPath;
        if (!path.StartsWith(VolumeGuidPathPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        var braced = path[VolumeGuidPathPrefix.Length..];
        return Guid.TryParseExact(braced, "B", out _) ? braced : null;
    }
}
