namespace TagSystem.Core.Library;

/// <summary>Per-library settings (spec §15). Null locations mean the default under the library root.</summary>
public sealed record LibrarySettings
{
    public string? FilesRoot { get; init; }
    public string? BackupFolder { get; init; }
    public int NearMatchDistance { get; init; } = 8;
    /// <summary>Unnormalised DCT AC energy / (32 * 255) of the 32x32 pHash block, 0..16; 0 is flat, photos about 1.5-2.5.</summary>
    public double LowDetailFloor { get; init; } = 0.02;
    public long PixelLimit { get; init; } = 268_000_000L;
    public long AnimationWorkCap { get; init; } = 2_000_000_000L;
    public int TrashDays { get; init; } = 30;
    public bool RememberDeleted { get; init; } = true;
    public bool DeleteOriginalsDefault { get; init; }
    /// <summary>Cap of the <c>t768</c> and <c>loop</c> thumbnails in <c>thumbs.db</c> (spec §7.1), 256 MB to 64 GB.</summary>
    public long ThumbCacheCapBytes { get; init; } = 2L << 30;
}
