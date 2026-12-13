namespace TagSystem.Media.Platform;

/// <summary>What this user's Recycle Bin settings for a volume say about recycling one file there.</summary>
internal enum RecycleBinSettingsVerdict
{
    /// <summary>
    /// The settings allow it, or what they would need to judge it is unknown: the shell, and the progress sink's guard, decide.
    /// </summary>
    MayRecycle,

    /// <summary>"Don't move files to the Recycle Bin" is on for the volume (<c>NukeOnDelete</c>).</summary>
    BinTurnedOff,

    /// <summary>
    /// The file is larger than the volume's Recycle Bin may hold: its <c>MaxCapacity</c>, or without one 5% of the volume.
    /// </summary>
    FileTooBig,
}

/// <summary>
/// The decision behind <see cref="WindowsRecycleBin"/>'s settings check (ST-M1-3), pure so that it runs and is tested on
/// every OS. Windows keeps each volume's Recycle Bin settings under HKCU <see cref="VolumesKey"/><c>\{volume GUID}</c>:
/// <see cref="NukeOnDeleteValue"/> (DWORD; non-zero deletes instead of recycling) and <see cref="MaxCapacityValue"/> (DWORD;
/// the bin's size in MB). For either, the shell answers <c>SHQueryRecycleBinW</c> as usual, and a delete would be permanent.
/// An absent NukeOnDelete means recycling is on. An absent MaxCapacity means the default size, a share of the volume that
/// Windows does not record. It is judged against 5% of the volume's total size: a lower bound for Windows' default on every
/// version we target, so a file larger than that is kept even if this bin could have held it. A MaxCapacity that is not a
/// DWORD counts as absent. A NukeOnDelete that is not a DWORD, a file size that could not be read, or a missing MaxCapacity
/// on a volume whose size could not be read is unknown and is not a reason to keep the file: the progress sink's guard
/// still stands between it and a permanent delete.
/// </summary>
internal static class RecycleBinSettings
{
    public const string VolumesKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume";
    public const string NukeOnDeleteValue = "NukeOnDelete";
    public const string MaxCapacityValue = "MaxCapacity";

    private const long BytesPerMb = 1024 * 1024;
    private const string VolumeGuidPathPrefix = @"\\?\Volume";

    // Without MaxCapacity, the limit is 5% (1/20) of the volume. Floor division keeps it exact for whole bytes: a size is
    // larger than volume/20 exactly when it is larger than floor(volume/20).
    private const long DefaultCapacityDivisor = 20;

    /// <param name="nukeOnDelete">The volume's <c>NukeOnDelete</c> as <c>RegistryKey.GetValue</c> returns it (a DWORD is an <see cref="int"/>).</param>
    /// <param name="maxCapacityMb">The volume's <c>MaxCapacity</c>, the same way.</param>
    /// <param name="fileSize">The file's size in bytes; null when it could not be read.</param>
    /// <param name="volumeSize">The volume's total size in bytes; null when it could not be read.</param>
    public static RecycleBinSettingsVerdict Judge(object? nukeOnDelete, object? maxCapacityMb, long? fileSize, long? volumeSize)
    {
        if (nukeOnDelete is int nuke && nuke != 0) return RecycleBinSettingsVerdict.BinTurnedOff;
        if (fileSize is not long size) return RecycleBinSettingsVerdict.MayRecycle;

        // A DWORD is unsigned: (uint) keeps 0xFFFFFFFF a size, and the long product cannot overflow.
        var limit = maxCapacityMb is int mb ? (uint)mb * BytesPerMb : volumeSize / DefaultCapacityDivisor;
        return limit is long bytes && size > bytes ? RecycleBinSettingsVerdict.FileTooBig : RecycleBinSettingsVerdict.MayRecycle;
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
