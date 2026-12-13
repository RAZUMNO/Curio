using TagSystem.Core.Files;

namespace TagSystem.Media.Platform;

/// <summary>The platform's Recycle Bin (ST-M1-3): the Windows one, or one that never deletes anything elsewhere.</summary>
public static class RecycleBinFactory
{
    public static IRecycleBin Create() => OperatingSystem.IsWindows() ? new WindowsRecycleBin() : new UnsupportedRecycleBin();
}
