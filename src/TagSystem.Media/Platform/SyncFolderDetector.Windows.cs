using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TagSystem.Media.Platform;

public sealed partial class SyncFolderDetector
{
    private const int CfSyncRootInfoBasic = 0;     // CF_SYNC_ROOT_INFO_BASIC
    private const int CfSyncRootInfoProvider = 2;  // CF_SYNC_ROOT_INFO_PROVIDER
    private const uint DriveRemote = 4;            // DRIVE_REMOTE
    private const int ProviderNameChars = 256;     // CF_MAX_PROVIDER_NAME_LENGTH + 1

    /// <summary>
    /// The Cloud Files provider that owns <paramref name="path"/>, or null. The query fails for a path that does not exist
    /// yet, so it runs on the nearest existing ancestor.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static unsafe string? CloudSyncRootProvider(string path)
    {
        var existing = NearestExisting(path, Directory.Exists);
        if (existing is null) return null;
        try
        {
            long basic;                            // CF_SYNC_ROOT_BASIC_INFO { LARGE_INTEGER SyncRootFileId }
            if (CfGetSyncRootInfoByPath(existing, CfSyncRootInfoBasic, &basic, sizeof(long), out _) < 0) return null;

            // CF_SYNC_ROOT_PROVIDER_INFO { CF_SYNC_PROVIDER_STATUS (4 bytes); WCHAR ProviderName[256]; WCHAR ProviderVersion[256] } = 1028 bytes
            const int infoBytes = 4 + (2 * ProviderNameChars) + (2 * ProviderNameChars);
            var buffer = stackalloc byte[infoBytes];
            if (CfGetSyncRootInfoByPath(existing, CfSyncRootInfoProvider, buffer, infoBytes, out _) >= 0)
            {
                var span = new ReadOnlySpan<char>(buffer + 4, ProviderNameChars);
                var end = span.IndexOf('\0');
                var name = (end < 0 ? span : span[..end]).ToString().Trim();
                if (name.Length > 0) return name;
            }

            return "Cloud Files";
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool IsRemoteDrive(string path)
    {
        var root = Path.GetPathRoot(path);
        return !string.IsNullOrEmpty(root) && GetDriveTypeW(root) == DriveRemote;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("cldapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int CfGetSyncRootInfoByPath(string filePath, int infoClass, void* info, uint infoLength, out uint returnedLength);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetDriveTypeW(string rootPathName);
}
