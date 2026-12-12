namespace TagSystem.Media.Platform;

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
    public IEnumerable<(string Provider, string Root)> Roots()
    {
        if (!OperatingSystem.IsWindows()) yield break;
        foreach (var drive in DriveInfo.GetDrives())
        {
            string label;
            try
            {
                if (!drive.IsReady) continue;
                label = drive.VolumeLabel;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (string.Equals(label, "Google Drive", StringComparison.OrdinalIgnoreCase)) yield return ("Google Drive", drive.RootDirectory.FullName);
        }
    }
}
