namespace TagSystem.Core.Files;

public readonly record struct FileStat(string Path, long Size, long LastWriteMs);

/// <summary>All library file access goes through here (frame §7, ST-2).</summary>
public interface IFileStore
{
    Stream OpenRead(string path);

    /// <summary>Creates a new file and its parent directory; throws <see cref="IOException"/> if the file exists.</summary>
    Stream CreateNew(string path);

    /// <summary>Flushes buffered data all the way to disk.</summary>
    void Flush(Stream stream);

    /// <summary>
    /// Same-volume rename that never overwrites, creating the target directory. Failures are the same on every OS:
    /// target exists is an <see cref="IOException"/> with HResult 0x80070050 (ERROR_FILE_EXISTS); another volume is an
    /// <see cref="IOException"/> with HResult 0x80070011; a missing source is a <see cref="FileNotFoundException"/>.
    /// Paths containing NUL throw <see cref="ArgumentException"/>.
    /// </summary>
    void MoveAtomic(string from, string to);

    void Delete(string path);

    /// <summary>
    /// True when a file is at <paramref name="path"/>. False when none is, and also when the path cannot be looked at (a
    /// folder on it denies access or cannot be reached): a caller that must not take one for the other lists the folder
    /// (<see cref="Enumerate"/> throws for one that cannot be read).
    /// </summary>
    bool Exists(string path);

    /// <summary>The file at <paramref name="path"/>; null when <see cref="Exists"/> would say false, with the same caveat.</summary>
    FileStat? Stat(string path);

    /// <summary>
    /// The files directly in <paramref name="directory"/>, hidden and system ones too. Skips folders and reparse points
    /// (symbolic links, junctions, cloud placeholders and the like, to files or to folders): <see cref="EnumerateEntries"/>
    /// lists them, and <see cref="IsReparsePoint"/> tells which are. A <paramref name="directory"/> that is itself a reparse
    /// point is followed: the files of what it points to are listed. None when the folder does not
    /// exist, and a folder that cannot be reached looks the same (a drive unplugged, a share dropped, a parent renamed), so a
    /// caller that must tell them apart looks for something it knows is there. A folder that exists but cannot be listed
    /// throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> (when enumerated) rather than look empty.
    /// </summary>
    IEnumerable<FileStat> Enumerate(string directory);

    /// <summary>
    /// The full paths of everything directly in <paramref name="directory"/>: files and folders, hidden and system ones and
    /// reparse points too (whether a folder is empty). None when the folder does not exist (or cannot be reached, as for
    /// <see cref="Enumerate"/>); a folder that exists but cannot be listed throws as there.
    /// </summary>
    IEnumerable<string> EnumerateEntries(string directory);

    /// <summary>
    /// True when <paramref name="path"/> is a reparse point (a symbolic link, junction, mount point, cloud placeholder and the
    /// like), to a file or to a folder, also one whose target is gone; false for a plain file or folder and when nothing is there.
    /// </summary>
    /// <exception cref="IOException">Or <see cref="UnauthorizedAccessException"/>: the path cannot be looked at.</exception>
    bool IsReparsePoint(string path);

    void EnsureDirectory(string directory);
}
