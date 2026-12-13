using System.Buffers.Binary;

namespace TagSystem.Core.Hashing;

/// <summary>A 32-byte hash (SHA-256 or pixel hash) with value equality.</summary>
public readonly record struct Hash256(ulong A, ulong B, ulong C, ulong D)
{
    public const int Size = 32;
    public static Hash256 Zero => default;

    public static Hash256 FromBytes(ReadOnlySpan<byte> b)
    {
        if (b.Length != Size) throw new ArgumentException($"Expected {Size} bytes, got {b.Length}.", nameof(b));
        return new Hash256(
            BinaryPrimitives.ReadUInt64BigEndian(b),
            BinaryPrimitives.ReadUInt64BigEndian(b[8..]),
            BinaryPrimitives.ReadUInt64BigEndian(b[16..]),
            BinaryPrimitives.ReadUInt64BigEndian(b[24..]));
    }

    public void WriteTo(Span<byte> dest)
    {
        if (dest.Length < Size) throw new ArgumentException($"Destination needs {Size} bytes, got {dest.Length}.", nameof(dest));
        BinaryPrimitives.WriteUInt64BigEndian(dest, A);
        BinaryPrimitives.WriteUInt64BigEndian(dest[8..], B);
        BinaryPrimitives.WriteUInt64BigEndian(dest[16..], C);
        BinaryPrimitives.WriteUInt64BigEndian(dest[24..], D);
    }

    public byte[] ToArray()
    {
        var b = new byte[Size];
        WriteTo(b);
        return b;
    }

    public string ToHex()
    {
        Span<byte> b = stackalloc byte[Size];
        WriteTo(b);
        return Convert.ToHexStringLower(b);
    }

    public static bool TryParseHex(string? s, out Hash256 hash)
    {
        hash = default;
        if (s is null || s.Length != Size * 2) return false;
        Span<byte> b = stackalloc byte[Size];
        if (Convert.FromHexString(s, b, out _, out var written) != System.Buffers.OperationStatus.Done || written != Size)
            return false;
        hash = FromBytes(b);
        return true;
    }

    public override string ToString() => ToHex();
}
