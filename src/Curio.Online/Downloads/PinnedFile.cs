using System.Security.Cryptography;

namespace Curio.Online.Downloads;

/// <summary>A file that is downloaded only as it is pinned here: its address, its length and the SHA-256 of its bytes.</summary>
public sealed record PinnedFile(Uri Address, long Size, string Sha256)
{
    /// <summary>Whether <paramref name="bytes"/> are the pinned ones.</summary>
    public bool Matches(ReadOnlySpan<byte> bytes) =>
        bytes.Length == Size && Convert.ToHexString(SHA256.HashData(bytes)).Equals(Sha256, StringComparison.OrdinalIgnoreCase);
}
