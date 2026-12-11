namespace TagSystem.Core.Files;

public enum RecycleResult
{
    Recycled,

    /// <summary>The volume cannot recycle: the file is still there.</summary>
    NoRecycleBin,

    /// <summary>Recycling failed: the file is still there.</summary>
    Failed,

    /// <summary>
    /// The file is gone but did not go to the Recycle Bin. ST-M1-3 forbids this and it should never happen; it is reported
    /// so that nothing claims the file was kept.
    /// </summary>
    DeletedPermanently,
}

/// <summary>Sends a user's original to the Recycle Bin, never deleting it permanently (ST-M1-3).</summary>
public interface IRecycleBin
{
    RecycleResult TryRecycle(string path);
    bool CanRecycleVolume(string path);
}
