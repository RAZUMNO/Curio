namespace TagSystem.Core.Library;

/// <summary>Per-library settings (spec §15). Null locations mean the default under the library root.</summary>
public sealed record LibrarySettings
{
    public string? FilesRoot { get; init; }
    public string? BackupFolder { get; init; }
    public int NearMatchDistance { get; init; } = 8;
    public double LowDetailFloor { get; init; } = 0.02;
    public long PixelLimit { get; init; } = 268_000_000L;
    public long AnimationWorkCap { get; init; } = 2_000_000_000L;
    public int TrashDays { get; init; } = 30;
    public bool RememberDeleted { get; init; } = true;
    public bool DeleteOriginalsDefault { get; init; }
}
