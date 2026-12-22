namespace Curio.Media.Platform;

public interface IKnownClientRoots
{
    IEnumerable<(string Provider, string Root)> Roots();
}

public sealed class NoKnownClientRoots : IKnownClientRoots
{
    public static readonly NoKnownClientRoots Instance = new();

    public IEnumerable<(string Provider, string Root)> Roots() => [];
}

/// <summary>
/// Sync clients that do not register a Cloud Files sync root (spec §3 layer 2). M1a covers the Google Drive for desktop
/// virtual drive, which is a drive labelled "Google Drive". Google Drive mirror folders, Yandex Disk and MEGA keep their
/// folder in their own config files, which cannot be inspected from the Linux development sessions; until a Windows smoke
/// run confirms those locations (docs/windows-smoke/M1.md), the folder-name layer covers them (the default mirror folder
/// name "My Drive", "YandexDisk", "MEGA").
/// </summary>
public sealed class WindowsKnownClientRoots : IKnownClientRoots
{
    public IEnumerable<(string Provider, string Root)> Roots() => OperatingSystem.IsWindows()
        ? Roots(DriveInfo.GetDrives().Select(d => new Volume(d.RootDirectory.FullName, () => d.DriveType, () => d.IsReady, () => d.VolumeLabel)))
        : [];

    /// <summary>One drive, its questions asked only when called.</summary>
    internal sealed record Volume(string Root, Func<DriveType> Type, Func<bool> IsReady, Func<string> Label);

    /// <summary>
    /// The Google Drive volumes among <paramref name="drives"/>. A network drive is never asked anything but its type: a
    /// disconnected one stalls for the network's timeout, and Google Drive for desktop mounts a local virtual drive.
    /// </summary>
    internal static IEnumerable<(string Provider, string Root)> Roots(IEnumerable<Volume> drives)
    {
        foreach (var drive in drives)
        {
            string label;
            try
            {
                if (drive.Type() == DriveType.Network || !drive.IsReady()) continue;
                label = drive.Label();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (string.Equals(label, "Google Drive", StringComparison.OrdinalIgnoreCase)) yield return ("Google Drive", drive.Root);
        }
    }
}
