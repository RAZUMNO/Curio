namespace TagSystem.Core.Files;

/// <summary>How a folder was found to be synced or remote (spec §3: the detection layers, first hit wins).</summary>
public enum SyncHitKind { CloudFilesSyncRoot, KnownClient, NetworkDrive, FolderName }

public sealed record SyncFolderHit(SyncHitKind Kind, string Provider);

/// <summary>Is a folder synced by a cloud client or on a network drive? (spec §3). Implemented in Media (Task 18).</summary>
public interface ISyncFolderDetector
{
    /// <summary>The first layer that recognises <paramref name="path"/>, or null when none does.</summary>
    SyncFolderHit? Detect(string path);
}
