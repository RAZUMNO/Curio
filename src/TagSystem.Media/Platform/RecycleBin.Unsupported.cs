using TagSystem.Core.Files;

namespace TagSystem.Media.Platform;

/// <summary>No Recycle Bin (Linux and macOS development machines): originals are always kept.</summary>
public sealed class UnsupportedRecycleBin : IRecycleBin
{
    public RecycleResult TryRecycle(string path) => RecycleResult.NoRecycleBin;

    public RecycleVolumeState ProbeVolume(string path) => RecycleVolumeState.NoRecycleBin;
}
