namespace Curio.Core.Files;

/// <summary>The name a folder has on its volume, whatever alias it was reached through.</summary>
public interface IFinalPaths
{
    /// <summary>
    /// The final path of the existing folder <paramref name="directory"/>, or null when it cannot be told. Never throws. Only
    /// to be compared with other answers of this method: its form (on Windows a volume GUID path) is not one to show or keep.
    /// </summary>
    string? Final(string directory);
}
