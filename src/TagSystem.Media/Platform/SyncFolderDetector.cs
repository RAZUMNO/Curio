using TagSystem.Core.Files;

namespace TagSystem.Media.Platform;

/// <summary>Layered sync-folder and network detection (spec §3). First hit wins.</summary>
public sealed partial class SyncFolderDetector(IKnownClientRoots? knownClients = null) : ISyncFolderDetector
{
    private static readonly (string Pattern, string Provider)[] FolderNames =
    [
        ("OneDrive*", "OneDrive"), ("Google Drive", "Google Drive"), ("My Drive", "Google Drive"), ("Dropbox", "Dropbox"),
        ("YandexDisk", "Yandex Disk"), ("Yandex.Disk", "Yandex Disk"), ("MEGA", "MEGA"), ("iCloudDrive", "iCloud"), ("pCloud*", "pCloud"),
    ];

    public SyncFolderHit? Detect(string path)
    {
        if (IsUncPath(path)) return new SyncFolderHit(SyncHitKind.NetworkDrive, "Network");
        var full = Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : path;
        if (OperatingSystem.IsWindows() && CloudSyncRootProvider(full) is { } provider) return new SyncFolderHit(SyncHitKind.CloudFilesSyncRoot, provider);
        foreach (var (name, root) in (knownClients ?? NoKnownClientRoots.Instance).Roots())
        {
            if (IsUnder(full, root)) return new SyncFolderHit(SyncHitKind.KnownClient, name);
        }

        if (OperatingSystem.IsWindows() && IsRemoteDrive(full)) return new SyncFolderHit(SyncHitKind.NetworkDrive, "Network");
        return MatchFolderName(full) is { } folder ? new SyncFolderHit(SyncHitKind.FolderName, folder) : null;
    }

    public static bool IsUncPath(string path) =>
        path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(@"\\.\UNC\", StringComparison.OrdinalIgnoreCase)
        || (path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal));

    public static string? MatchFolderName(string path)
    {
        foreach (var segment in path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var (pattern, provider) in FolderNames)
            {
                var hit = pattern.EndsWith('*')
                    ? segment.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase)
                    : segment.Equals(pattern, StringComparison.OrdinalIgnoreCase);
                if (hit) return provider;
            }
        }

        return null;
    }

    /// <summary>Is <paramref name="path"/> the folder <paramref name="root"/> or inside it? An empty root matches nothing.</summary>
    public static bool IsUnder(string path, string root)
    {
        static string Norm(string p) => p.Replace('/', '\\').TrimEnd('\\');
        if (string.IsNullOrWhiteSpace(root)) return false;
        var r = Norm(root);
        if (r.Length == 0) return false;
        var p = Norm(path);
        return p.Equals(r, StringComparison.OrdinalIgnoreCase) || p.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The path itself or its nearest parent for which <paramref name="exists"/> is true, walking up through both separator
    /// kinds and stopping at the root; null when none exists. The path may name a folder that is yet to be created.
    /// </summary>
    public static string? NearestExisting(string path, Func<string, bool> exists)
    {
        var current = path.Length > 1 ? path.TrimEnd('\\', '/') : path;
        while (current.Length > 0)
        {
            if (exists(current)) return current;
            var cut = current.LastIndexOfAny(['\\', '/']);
            if (cut < 0) return null;
            var parent = current[..(cut == 0 ? 1 : cut)];
            if (parent == current) return null;
            current = parent;
        }

        return null;
    }
}
