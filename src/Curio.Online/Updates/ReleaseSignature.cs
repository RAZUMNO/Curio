using System.Security.Cryptography;

namespace Curio.Online.Updates;

/// <summary>The one place that decides whether a list of versions is ours: ECDSA P-256 over SHA-256 of its exact bytes.</summary>
public static class ReleaseSignature
{
    private const int SignatureBytes = 64;
    private const int KeyBytes = 91;

    // How every P-256 public key begins as SubjectPublicKeyInfo, up to the two halves of its point. Compared byte for byte
    // because what .NET calls a curve differs between Windows and Linux.
    private static ReadOnlySpan<byte> P256 =>
    [
        0x30, 0x59, 0x30, 0x13, 0x06, 0x07, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x02, 0x01, 0x06, 0x08, 0x2A, 0x86, 0x48, 0xCE,
        0x3D, 0x03, 0x01, 0x07, 0x03, 0x42, 0x00, 0x04,
    ];

    /// <summary>
    /// True when <paramref name="signature"/> (Base64, IEEE P1363) is that of <paramref name="list"/> under one of
    /// <paramref name="publicKeys"/>. Anything missing or malformed is false; it never throws.
    /// </summary>
    public static bool IsValid(ReadOnlySpan<byte> list, string signature, IReadOnlyList<string> publicKeys)
    {
        // Room for one byte more than a signature, so that a longer one is told apart from a right one.
        Span<byte> signed = stackalloc byte[SignatureBytes + 1];
        if (signature is null || !Convert.TryFromBase64String(signature, signed, out var length) || length != SignatureBytes)
        {
            return false;
        }

        foreach (var publicKey in publicKeys)
        {
            if (Verifies(list, signed[..SignatureBytes], publicKey)) return true;
        }

        return false;
    }

    private static bool Verifies(ReadOnlySpan<byte> list, ReadOnlySpan<byte> signature, string publicKey)
    {
        Span<byte> key = stackalloc byte[KeyBytes + 1];
        if (publicKey is null || !Convert.TryFromBase64String(publicKey, key, out var length) || length != KeyBytes || !key.StartsWith(P256))
        {
            return false;
        }

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(key[..KeyBytes], out _);
            return ecdsa.VerifyData(list, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception e) when (e is CryptographicException or PlatformNotSupportedException)
        {
            // A point that is not on the curve. Windows calls that a curve it does not support.
            return false;
        }
    }
}
