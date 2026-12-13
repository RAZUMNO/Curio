using System.Buffers.Binary;

namespace TagSystem.Core.Hashing;

/// <summary>A 16-byte MD5 hash with value equality.</summary>
public readonly record struct Md5Hash(ulong A, ulong B)
{
    public const int Size = 16;
    public static Md5Hash Zero => default;

    public static Md5Hash FromBytes(ReadOnlySpan<byte> b)
    {
        if (b.Length != Size) throw new ArgumentException($"Expected {Size} bytes, got {b.Length}.", nameof(b));
        return new Md5Hash(BinaryPrimitives.ReadUInt64BigEndian(b), BinaryPrimitives.ReadUInt64BigEndian(b[8..]));
    }

    public void WriteTo(Span<byte> dest)
    {
        if (dest.Length < Size) throw new ArgumentException($"Destination needs {Size} bytes, got {dest.Length}.", nameof(dest));
        BinaryPrimitives.WriteUInt64BigEndian(dest, A);
        BinaryPrimitives.WriteUInt64BigEndian(dest[8..], B);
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

    public static bool TryParseHex(string? s, out Md5Hash hash)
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
