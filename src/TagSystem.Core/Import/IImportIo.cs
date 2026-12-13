namespace TagSystem.Core.Import;

public interface IFileTypeSniffer { FileType? Sniff(ReadOnlySpan<byte> head); }

public interface IStagingCopier { Task<StagedCopy> CopyAndHashAsync(string sourcePath, string tempPath, CancellationToken ct); }

public interface IMarkOfTheWeb { int? ReadZone(string path); }
