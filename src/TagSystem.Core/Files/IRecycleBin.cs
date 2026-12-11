namespace TagSystem.Core.Files;

public enum RecycleResult { Recycled, NoRecycleBin, Failed }

/// <summary>Sends a user's original to the Recycle Bin, never deleting it permanently (ST-M1-3).</summary>
public interface IRecycleBin
{
    RecycleResult TryRecycle(string path);
    bool CanRecycleVolume(string path);
}
