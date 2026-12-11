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

    /// <summary>
    /// True for a library file name, as the store, <c>.staging</c> and <c>.trash</c> name files: 64 lowercase hex digits
    /// (the SHA-256), a dot, and a valid extension (<see cref="ExtensionPolicy.IsValidExtension"/>). Anything else is not
    /// the library's and is left alone.
    /// </summary>
    public static bool TryParseStoreName(string name, out Hash256 sha, out string ext)
    {
        ArgumentNullException.ThrowIfNull(name);
        sha = default;
        ext = "";
        if (name.Length < 66 || name[64] != '.') return false;
        var hex = name.AsSpan(0, 64);
        foreach (var ch in hex)
        {
            if (!char.IsAsciiHexDigitLower(ch)) return false;
        }

        var e = name[65..];
        if (!ExtensionPolicy.IsValidExtension(e)) return false;
        sha = Hash256.FromBytes(Convert.FromHexString(hex));
        ext = e;
        return true;
    }

    private static string Checked(string ext) =>
        ExtensionPolicy.IsValidExtension(ext) ? ext : throw new ArgumentException($"Invalid file extension '{ext}'.", nameof(ext));

    public LibraryLayout WithFilesRoot(string newFilesRoot) => new(LibraryRoot, newFilesRoot, BackupFolder);
    public LibraryLayout WithBackupFolder(string newBackupFolder) => new(LibraryRoot, FilesRoot, newBackupFolder);
}
