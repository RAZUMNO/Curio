using TagSystem.Core.Files;

namespace TagSystem.Media.Platform;

/// <summary>What the Recycle Bin settings for a volume say about recycling one file there.</summary>
internal enum RecycleBinSettingsVerdict
{
    /// <summary>
    /// The settings allow it. The progress sink's guard still cancels a delete on a bin that is turned off, including
    /// when the settings that say so could not be read; nothing else keeps a file too big for the bin.
    /// </summary>
    MayRecycle,

    /// <summary>
    /// Recycling is off for the volume: the policy "Do not move deleted files to the Recycle Bin" (<c>NoRecycleFiles</c>),
    /// or the volume's "Don't move files to the Recycle Bin" (<c>NukeOnDelete</c>).
    /// </summary>
    BinTurnedOff,

    /// <summary>
    /// The file is larger than the volume's Recycle Bin may hold: the policy's share of the volume (<c>RecycleBinSize</c>),
    /// else the bin's <c>MaxCapacity</c>, else 5% of the volume.
    /// </summary>
    FileTooBig,

    /// <summary>
    /// The question "does the file fit the bin?" cannot be answered: the file's size cannot be read, or no capacity can be
    /// determined (a size policy, or no size policy and no <c>MaxCapacity</c>, with the volume's total size unreadable), or a
    /// settings key could not be read. The original is kept, like <see cref="FileTooBig"/>: the sink cannot save a file too
    /// big for the bin.
    /// </summary>
    SizeUnknown,
}

/// <summary>
/// The Group Policy values that override this user's Recycle Bin settings, as <c>RegistryKey.GetValue</c> returns them from
/// <see cref="RecycleBinSettings.PoliciesKey"/> under HKLM (<c>Machine…</c>) and HKCU (<c>User…</c>): a DWORD is an
/// <see cref="int"/>, an absent value is null. The default is no policy set.
/// </summary>
internal readonly record struct RecycleBinPolicies
{
    public object? MachineNoRecycleFiles { get; init; }
    public object? UserNoRecycleFiles { get; init; }
    public object? MachineRecycleBinSize { get; init; }
    public object? UserRecycleBinSize { get; init; }
}

/// <summary>
/// The decision behind <see cref="WindowsRecycleBin"/>'s settings check (ST-M1-3), pure so that it runs and is tested on
/// every OS. On a volume whose bin is turned off, or for a file too big for the bin, <c>SHQueryRecycleBinW</c> answers as
/// usual and the shell deletes permanently. For a bin that is turned off, the progress sink's guard cancels that delete as
/// well. For a file too big for the bin it cannot: the shell announces the delete to the sink as a recycle and then deletes
/// the file (Windows CI, M1a final review). This check is the only thing that keeps such a file.
/// <para>
/// The settings, in the order they count:
/// <list type="bullet">
/// <item>Group Policy, under <see cref="PoliciesKey"/> in HKLM and HKCU. As the shell reads a policy, HKLM's value counts
/// when it is there, else HKCU's. <see cref="NoRecycleFilesValue"/> (DWORD; non-zero turns the bin off on every volume; 0
/// restricts nothing, so the volume's own setting still counts) and <see cref="RecycleBinSizeValue"/> (DWORD; the bin's size
/// as a percent of each volume, counted in whole MB of the volume and rounded down to whole MB, no more than any rounding
/// the shell may apply; over 100% is the whole volume). A size policy counts instead of the volume's MaxCapacity.</item>
/// <item>This user's settings for the volume, under HKCU <see cref="VolumesKey"/><c>\{volume GUID}</c>:
/// <see cref="NukeOnDeleteValue"/> (DWORD; non-zero turns the bin off) and <see cref="MaxCapacityValue"/> (DWORD; the bin's
/// size in MB).</item>
/// <item>Without a size policy or a MaxCapacity, the default size: a share of the volume that Windows does not record. It
/// is judged against 5% of the volume's total size, a lower bound for Windows' default on every version we target, so a
/// file larger than that is kept even if this bin could have held it.</item>
/// </list>
/// A value that is not a DWORD counts as absent. When the size question cannot be answered (the file's size could not be
/// read, or the bin's size cannot be determined because a size policy or the default size needs the volume's size and it is
/// unreadable, or a settings or policy key could not be read) the verdict is
/// <see cref="RecycleBinSettingsVerdict.SizeUnknown"/> and the original is kept: the progress sink does not stop the shell
/// from deleting a file too big for the bin, so it is no fallback. For the question whether the bin is turned off it is
/// (the sink stops that delete), so an unknown there still leaves the decision to the sink.
/// </para>
/// </summary>
internal static class RecycleBinSettings
{
    public const string VolumesKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume";
    public const string NukeOnDeleteValue = "NukeOnDelete";
    public const string MaxCapacityValue = "MaxCapacity";
    public const string PoliciesKey = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
    public const string NoRecycleFilesValue = "NoRecycleFiles";
    public const string RecycleBinSizeValue = "RecycleBinSize";

    private const long BytesPerMb = 1024 * 1024;
    private const string VolumeGuidPathPrefix = @"\\?\Volume";

    // Without MaxCapacity, the limit is 5% (1/20) of the volume. Floor division keeps it exact for whole bytes: a size is
    // larger than volume/20 exactly when it is larger than floor(volume/20).
    private const long DefaultCapacityDivisor = 20;

    /// <param name="nukeOnDelete">The volume's <c>NukeOnDelete</c> as <c>RegistryKey.GetValue</c> returns it (a DWORD is an <see cref="int"/>).</param>
    /// <param name="maxCapacityMb">The volume's <c>MaxCapacity</c>, the same way.</param>
    /// <param name="fileSize">The file's size in bytes; null when it could not be read.</param>
    /// <param name="volumeSize">The volume's total size in bytes; null when it could not be read.</param>
    /// <param name="policies">The Group Policy values; the default is none set.</param>
    /// <param name="settingsUnreadable">True when a settings or policy key could not be read (not merely absent).</param>
    public static RecycleBinSettingsVerdict Judge(
        object? nukeOnDelete, object? maxCapacityMb, long? fileSize, long? volumeSize, RecycleBinPolicies policies = default,
        bool settingsUnreadable = false)
    {
        if (TurnedOff(nukeOnDelete, policies)) return RecycleBinSettingsVerdict.BinTurnedOff;
        if (fileSize is not long size || settingsUnreadable) return RecycleBinSettingsVerdict.SizeUnknown;

        // A DWORD is unsigned: (uint) keeps 0xFFFFFFFF a size, and the long product cannot overflow.
        // A size policy replaces MaxCapacity: with the volume's size unreadable the bin's size is unknown, no fallback.
        var percent = Policy(policies.MachineRecycleBinSize, policies.UserRecycleBinSize);
        var limit = percent is uint p
            ? PolicyBinSize(p, volumeSize)
            : maxCapacityMb is int mb ? (uint)mb * BytesPerMb : volumeSize / DefaultCapacityDivisor;
        if (limit is not long bytes) return RecycleBinSettingsVerdict.SizeUnknown;
        return size > bytes ? RecycleBinSettingsVerdict.FileTooBig : RecycleBinSettingsVerdict.MayRecycle;
    }

    /// <summary>
    /// What the volume's settings say about its bin, before any file is asked about: turned off (by policy or
    /// <c>NukeOnDelete</c>, as <see cref="Judge"/> reads them), else <see cref="RecycleVolumeState.Unknown"/> when a settings
    /// or policy key could not be read, else <see cref="RecycleVolumeState.Available"/>.
    /// </summary>
    public static RecycleVolumeState JudgeVolume(object? nukeOnDelete, RecycleBinPolicies policies = default, bool settingsUnreadable = false) =>
        TurnedOff(nukeOnDelete, policies) ? RecycleVolumeState.TurnedOff
        : settingsUnreadable ? RecycleVolumeState.Unknown
        : RecycleVolumeState.Available;

    /// <summary>
    /// The result of a file the settings keep (each cause its own), or null when they allow recycling it. Fails safe
    /// (ST-M1-3): only <see cref="RecycleBinSettingsVerdict.MayRecycle"/> is null; a verdict not named here keeps the file
    /// as <see cref="RecycleResult.SizeUnknown"/>, so it never reaches <c>IFileOperation</c>, which deletes a file too big
    /// for the bin permanently.
    /// </summary>
    public static RecycleResult? KeptFor(RecycleBinSettingsVerdict verdict) => verdict switch
    {
        RecycleBinSettingsVerdict.MayRecycle => null,
        RecycleBinSettingsVerdict.BinTurnedOff => RecycleResult.RecycleBinOff,
        RecycleBinSettingsVerdict.FileTooBig => RecycleResult.TooBigForRecycleBin,
        _ => RecycleResult.SizeUnknown,
    };

    /// <summary>
    /// The result of a delete the progress sink's guard cancelled, by what the volume's bin can do now: a bin turned off
    /// meanwhile is <see cref="RecycleResult.RecycleBinOff"/>; anything else is taken as no Recycle Bin.
    /// </summary>
    public static RecycleResult RefusedResult(RecycleVolumeState now) =>
        now == RecycleVolumeState.TurnedOff ? RecycleResult.RecycleBinOff : RecycleResult.NoRecycleBin;

    private static bool TurnedOff(object? nukeOnDelete, RecycleBinPolicies policies) =>
        Policy(policies.MachineNoRecycleFiles, policies.UserNoRecycleFiles) is > 0u || nukeOnDelete is int nuke && nuke != 0;

    // The value of a policy that counts: HKLM's when it is a DWORD, else HKCU's; null when neither is. A DWORD is unsigned.
    private static uint? Policy(object? machine, object? user) => machine is int m ? (uint)m : user is int u ? (uint)u : null;

    // The bin's size under a size policy: whole MB of the volume times the percent (at most 100), rounded down to whole MB.
    // At most 2^43 MB times 100: no overflow. Null without a volume size.
    private static long? PolicyBinSize(uint percent, long? volumeSize) =>
        volumeSize is long volume ? volume / BytesPerMb * Math.Min(percent, 100u) / 100 * BytesPerMb : null;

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
