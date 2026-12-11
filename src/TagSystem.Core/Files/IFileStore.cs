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
    bool Exists(string path);
    FileStat? Stat(string path);
    IEnumerable<FileStat> Enumerate(string directory);

    /// <summary>
    /// The full paths of everything directly in <paramref name="directory"/>: files and folders, hidden and system ones too
    /// (whether a folder is empty). None when the folder does not exist.
    /// </summary>
    IEnumerable<string> EnumerateEntries(string directory);
    void EnsureDirectory(string directory);
}
