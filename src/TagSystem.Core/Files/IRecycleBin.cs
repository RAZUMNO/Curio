namespace TagSystem.Core.Files;

/// <summary>What became of a file the Recycle Bin was asked to take. Every value but Recycled and DeletedPermanently means it is still there.</summary>
public enum RecycleResult
{
    Recycled,

    /// <summary>The file's volume has no Recycle Bin (a network path, a drive without one): the file is still there.</summary>
    NoRecycleBin,

    /// <summary>Recycling failed: the file is still there.</summary>
    Failed,

    /// <summary>
    /// The file is gone but did not go to the Recycle Bin. ST-M1-3 forbids this and it should never happen; it is reported
    /// so that nothing claims the file was kept.
    /// </summary>
    DeletedPermanently,

    /// <summary>The Recycle Bin is turned off for the file's volume (by the user or by Group Policy): the file is still there.</summary>
    RecycleBinOff,

    /// <summary>The file is larger than its volume's Recycle Bin may hold (the shell would delete it permanently): the file is still there.</summary>
    TooBigForRecycleBin,

    /// <summary>
    /// Whether the file fits its volume's Recycle Bin cannot be told (its size, the bin's size or the bin's settings could not
    /// be read): the file is still there.
    /// </summary>
    SizeUnknown,
}

/// <summary>What a volume's Recycle Bin can do, before any file is asked about (the import dialog's Recycle Bin notes).</summary>
public enum RecycleVolumeState
{
    /// <summary>The volume has a Recycle Bin and it is on; a file may still be too big for it.</summary>
    Available,

    /// <summary>The volume has no Recycle Bin (a network path, a drive without one, or an OS without one).</summary>
    NoRecycleBin,

    /// <summary>The volume's Recycle Bin is turned off (by the user or by Group Policy).</summary>
    TurnedOff,

    /// <summary>The volume answers but its Recycle Bin settings cannot be read.</summary>
    Unknown,
}

/// <summary>Sends a user's original to the Recycle Bin, never deleting it permanently (ST-M1-3).</summary>
public interface IRecycleBin
{
    RecycleResult TryRecycle(string path);

    /// <summary>What the Recycle Bin of the volume that holds <paramref name="path"/> can do. Never throws.</summary>
    RecycleVolumeState ProbeVolume(string path);
}
