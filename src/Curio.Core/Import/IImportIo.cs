namespace Curio.Core.Import;

public interface IFileTypeSniffer { FileType? Sniff(ReadOnlySpan<byte> head); }

public interface IStagingCopier { Task<StagedCopy> CopyAndHashAsync(string sourcePath, string tempPath, CancellationToken ct); }

public interface IMarkOfTheWeb
{
    int? ReadZone(string path);

    /// <summary>
    /// Marks the file as coming from <paramref name="zone"/>. Nothing where that cannot be kept (outside Windows, or a drive
    /// without streams such as exFAT); only a full disk throws.
    /// </summary>
    void WriteZone(string path, int zone);
}
