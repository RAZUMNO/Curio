namespace TagSystem.Core.Files;

/// <summary>Free bytes available to the user on the volume holding a directory (spec §9.1).</summary>
public interface IFreeSpace
{
    long AvailableBytes(string directory);
}
