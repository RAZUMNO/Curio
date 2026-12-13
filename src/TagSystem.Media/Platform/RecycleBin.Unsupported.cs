using TagSystem.Core.Files;

namespace TagSystem.Media.Platform;

/// <summary>No Recycle Bin (Linux and macOS development machines): originals are always kept.</summary>
public sealed class UnsupportedRecycleBin : IRecycleBin
{
    public RecycleResult TryRecycle(string path) => RecycleResult.NoRecycleBin;

    public bool CanRecycleVolume(string path) => false;
}
