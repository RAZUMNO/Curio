using TagSystem.Core.Hashing;

namespace TagSystem.Core.Library;

/// <summary>Every on-disk location of a library (spec §3, frame §5). Pure: no file access.</summary>
public sealed class LibraryLayout(string libraryRoot, string filesRoot, string backupFolder)
{
    public string LibraryRoot { get; } = libraryRoot;
    public string FilesRoot { get; } = filesRoot;
    public string BackupFolder { get; } = backupFolder;

    public string LibraryDb => Path.Combine(LibraryRoot, "library.db");
    public string ThumbsDb => Path.Combine(LibraryRoot, "thumbs.db");
    public string LockFile => Path.Combine(LibraryRoot, "library.lock");
    public string DecodingDir => Path.Combine(LibraryRoot, ".decoding");
    public string BackupTempDir => Path.Combine(LibraryRoot, ".backup-tmp");
    public string StagingDir => Path.Combine(FilesRoot, ".staging");
    public string TrashDir => Path.Combine(FilesRoot, ".trash");

    public static string Shard(Hash256 sha) => (sha.A >> 56).ToString("x2");

    public string StoredPath(Hash256 sha, string ext) => Path.Combine(FilesRoot, Shard(sha), $"{sha.ToHex()}.{Checked(ext)}");
    public string StagedPath(Hash256 sha, string ext) => Path.Combine(StagingDir, $"{sha.ToHex()}.{Checked(ext)}");
    public string StagingTempPath(Guid id) => Path.Combine(StagingDir, $"{id:N}.part");
    public string TrashPath(Hash256 sha, string ext) => Path.Combine(TrashDir, $"{sha.ToHex()}.{Checked(ext)}");

    private static string Checked(string ext) =>
        ExtensionPolicy.IsValidExtension(ext) ? ext : throw new ArgumentException($"Invalid file extension '{ext}'.", nameof(ext));

    public LibraryLayout WithFilesRoot(string newFilesRoot) => new(LibraryRoot, newFilesRoot, BackupFolder);
    public LibraryLayout WithBackupFolder(string newBackupFolder) => new(LibraryRoot, FilesRoot, newBackupFolder);
}
