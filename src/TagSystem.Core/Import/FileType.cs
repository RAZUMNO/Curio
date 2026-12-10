using TagSystem.Core.Hashing;

namespace TagSystem.Core.Import;

public enum MediaKind { Image, Video, Vector, Other }

public sealed record FileType(string Mime, string Ext, MediaKind Kind);

/// <summary>Result of copying a source into staging. <paramref name="Head"/> is the first 4096 bytes.</summary>
public sealed record StagedCopy(string TempPath, Hash256 Sha256, Md5Hash Md5, long Size, byte[] Head);

public sealed class SourceChangedException(string path) : IOException($"The file changed while it was being imported: {path}");
