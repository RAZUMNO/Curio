using System.Text.Json;
using System.Text.Json.Serialization;
using Curio.Core.Updates;

namespace Curio.Online.Updates;

/// <summary>
/// The package a list of versions (<c>releases.win.json</c>, as <c>vpk</c> writes it) offers, once our signature of the list
/// has been checked. <see cref="Bytes"/> and <see cref="Signature"/> are kept to check it again before installing.
/// </summary>
public sealed record SignedList(Version Version, string FileName, long Size, string Sha256, byte[] Bytes, string Signature)
{
    /// <summary>No package of Curio is larger: a longer one is not downloaded.</summary>
    public const long MaxPackageBytes = 500 * 1024 * 1024;

    /// <summary>A longer list is not one of ours, whether it comes from GitHub or lies on the disk.</summary>
    public const int MaxListBytes = 64 * 1024;

    public const int MaxSignatureBytes = 1024;

    /// <summary>The install id: it names the program folder and every package, and never changes (MU spec §6).</summary>
    public const string PackageId = "CurioApp";

    public static string PackageName(Version version) => $"{PackageId}-{ReleaseVersion.Text(version)}-full.nupkg";

    public static SignedList Read(byte[] list, string signature, IReadOnlyList<string> keys)
    {
        // Before anything is parsed: a list that is not ours gets no say at all.
        if (!ReleaseSignature.IsValid(list, signature, keys)) throw new UpdateException(UpdateProblem.NotSigned);

        VelopackList? read;
        try
        {
            // The signature covers a byte order mark; the JSON reader must not see it.
            ReadOnlySpan<byte> json = list;
            if (json.StartsWith("\uFEFF"u8)) json = json[3..];
            read = JsonSerializer.Deserialize(json, VelopackJson.Default.VelopackList);
        }
        catch (JsonException e)
        {
            throw new UpdateException(UpdateProblem.Unreadable, e);
        }

        // One whole package and no other: there is never a choice to make. Parts (deltas) are not used.
        if (read?.Assets is not { } assets || assets.Any(a => a?.Type is not ("Full" or "Delta"))
            || assets.Where(a => a!.Type == "Full").ToArray() is not [{ PackageId: PackageId } asset]
            || ReleaseVersion.Parse(asset.Version) is not { } version
            // The name becomes a file's path, so only the one that belongs to the version will do.
            || asset.FileName != PackageName(version)
            || asset.Size is < 1 or > MaxPackageBytes
            || asset.SHA256 is not { Length: 64 } hash || !hash.All(char.IsAsciiHexDigit))
        {
            throw new UpdateException(UpdateProblem.Unreadable);
        }

        // Velopack compares hashes letter by letter, in capitals.
        return new SignedList(version, asset.FileName, asset.Size, hash.ToUpperInvariant(), list, signature);
    }
}

internal sealed record VelopackList(VelopackAsset?[]? Assets);

internal sealed record VelopackAsset(string? PackageId, string? Version, string? Type, string? FileName, string? SHA256, long Size);

// A field said twice is refused: which of the two counts is not left to the reader.
[JsonSourceGenerationOptions(AllowDuplicateProperties = false)]
[JsonSerializable(typeof(VelopackList))]
internal sealed partial class VelopackJson : JsonSerializerContext;
