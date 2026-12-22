using Curio.Core.Files;

namespace Curio.Media.Platform;

/// <summary>Layered sync-folder and network detection (spec §3). First hit wins.</summary>
public sealed partial class SyncFolderDetector(IKnownClientRoots? knownClients = null) : ISyncFolderDetector
{
    private static readonly (string Pattern, string Provider)[] FolderNames =
    [
        ("OneDrive*", "OneDrive"), ("Google Drive", "Google Drive"), ("My Drive", "Google Drive"), ("Dropbox", "Dropbox"),
        ("YandexDisk", "Yandex Disk"), ("Yandex.Disk", "Yandex Disk"), ("MEGA", "MEGA"), ("iCloudDrive", "iCloud"), ("pCloud*", "pCloud"),
    ];

    /// <summary>The known sync clients looked for (layer 2).</summary>
    public IKnownClientRoots KnownClients => knownClients ?? NoKnownClientRoots.Instance;

    public SyncFolderHit? Detect(string path)
    {
        if (IsUncPath(path)) return new SyncFolderHit(SyncHitKind.NetworkDrive, "Network");
        var full = Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : path;
        if (IsUncPath(full)) return new SyncFolderHit(SyncHitKind.NetworkDrive, "Network");
        if (OperatingSystem.IsWindows() && CloudSyncRootProvider(full) is { } provider) return new SyncFolderHit(SyncHitKind.CloudFilesSyncRoot, provider);
        foreach (var (name, root) in KnownClients.Roots())
        {
            if (IsUnder(full, root)) return new SyncFolderHit(SyncHitKind.KnownClient, name);
        }

        if (OperatingSystem.IsWindows() && IsRemoteDrive(full)) return new SyncFolderHit(SyncHitKind.NetworkDrive, "Network");
        return MatchFolderName(full) is { } folder ? new SyncFolderHit(SyncHitKind.FolderName, folder) : null;
    }

    public static bool IsUncPath(string path)
    {
        var p = path.Replace('/', '\\'); // Windows accepts either separator, also mixed
        return p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith(@"\\.\UNC\", StringComparison.OrdinalIgnoreCase)
            || (p.StartsWith(@"\\", StringComparison.Ordinal) && !p.StartsWith(@"\\?\", StringComparison.Ordinal) && !p.StartsWith(@"\\.\", StringComparison.Ordinal));
    }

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
    /// kinds and ending at the root (returned with its separator: <c>X:\</c>, <c>\\?\X:\</c>, <c>/</c>); null when none exists.
    /// A path without a lexically recognisable root (a drive-relative <c>X:</c>, a relative path) is never queried.
    /// The path may name a folder that is yet to be created.
    /// </summary>
    public static string? NearestExisting(string path, Func<string, bool> exists)
    {
        var rootLength = RootLength(path);
        if (rootLength < 0) return null;
        var root = path[..rootLength];
        var current = root + path[rootLength..].TrimEnd('\\', '/');
        while (true)
        {
            if (exists(current)) return current;
            if (current.Length <= rootLength) return null;
            var cut = current.LastIndexOfAny(['\\', '/']);
            current = cut < rootLength ? root : current[..cut];
        }
    }

    /// <summary>Length of the leading root including its separator, or -1 when the path has no such root.</summary>
    private static int RootLength(string path)
    {
        static bool Sep(char c) => c is '\\' or '/';
        static bool Drive(string p, int at) => p.Length >= at + 3 && char.IsAsciiLetter(p[at]) && p[at + 1] == ':' && Sep(p[at + 2]);
        if (path.Length >= 4 && Sep(path[0]) && Sep(path[1]) && path[2] is '?' or '.' && Sep(path[3])) return Drive(path, 4) ? 7 : -1;
        if (Drive(path, 0)) return 3;
        return path.Length > 0 && Sep(path[0]) ? 1 : -1;
    }
}
