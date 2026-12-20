using TagSystem.Core.Hashing;

namespace TagSystem.Core.Import;

public enum MediaKind { Image, Video, Vector, Other }

public sealed record FileType(string Mime, string Ext, MediaKind Kind)
{
    /// <summary>
    /// The type of a stored file, from the MIME type and extension the sniffer gave it at import: SVG is a vector, any other
    /// <c>image/</c> an image, <c>video/</c> a video, anything else (<c>application/octet-stream</c>) has no media kind.
    /// </summary>
    public static FileType FromStored(string mime, string ext)
    {
        ArgumentNullException.ThrowIfNull(mime);
        var kind = mime == "image/svg+xml" ? MediaKind.Vector
            : mime.StartsWith("video/", StringComparison.Ordinal) ? MediaKind.Video
            : mime.StartsWith("image/", StringComparison.Ordinal) ? MediaKind.Image
            : MediaKind.Other;
        return new FileType(mime, ext, kind);
    }
}

/// <summary>
/// Result of copying a source into staging. <paramref name="Head"/> is the first 4096 bytes. <paramref name="Size"/> and
/// <paramref name="SourceLastWriteMs"/> are the source's size and last-write time (UTC Unix ms), the same at the start and the
/// end of the copy: the stat these bytes belong to, which the source must still have when it is recycled (spec §5 step 8).
/// </summary>
public sealed record StagedCopy(string TempPath, Hash256 Sha256, Md5Hash Md5, long Size, byte[] Head, long SourceLastWriteMs);

public sealed class SourceChangedException(string path) : IOException($"The file changed while it was being imported: {path}");
