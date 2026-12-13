using System.Buffers.Binary;

namespace TagSystem.Media.Imaging;

/// <summary>
/// Recognizes a standard sRGB ICC profile by its colorimetry, not its bytes (ST-M1-7).
/// The input is untrusted: every offset and size is bounds-checked and a malformed profile
/// yields <c>false</c>, never an exception.
/// </summary>
public static class SrgbProfile
{
    private const double XyzTol = 0.0025, CurveTol = 0.004;
    private const int HeaderSize = 128, TagEntrySize = 12;

    public static bool IsStandardSrgb(ReadOnlySpan<byte> icc)
    {
        if (icc.Length < HeaderSize + 4 || !icc.Slice(36, 4).SequenceEqual("acsp"u8)) return false;
        return Xyz(icc, "rXYZ"u8, 0.4361, 0.2225, 0.0139)
            && Xyz(icc, "gXYZ"u8, 0.3851, 0.7169, 0.0971)
            && Xyz(icc, "bXYZ"u8, 0.1431, 0.0606, 0.7141)
            && (Xyz(icc, "wtpt"u8, 0.9642, 1.0, 0.8249) || Xyz(icc, "wtpt"u8, 0.9505, 1.0, 1.0890))
            && Trc(icc, "rTRC"u8) && Trc(icc, "gTRC"u8) && Trc(icc, "bTRC"u8);
    }

    /// <summary>Finds a tag's data; empty when absent or when its offset/size leaves the profile.</summary>
    private static ReadOnlySpan<byte> Tag(ReadOnlySpan<byte> icc, ReadOnlySpan<byte> sig)
    {
        var count = BinaryPrimitives.ReadUInt32BigEndian(icc[HeaderSize..]);
        var maxCount = (icc.Length - HeaderSize - 4) / TagEntrySize;
        if (count > (uint)maxCount) return default;
        for (var i = 0; i < (int)count; i++)
        {
            var e = icc.Slice(HeaderSize + 4 + i * TagEntrySize, TagEntrySize);
            if (!e[..4].SequenceEqual(sig)) continue;
            long off = BinaryPrimitives.ReadUInt32BigEndian(e[4..]);
            long len = BinaryPrimitives.ReadUInt32BigEndian(e[8..]);
            return off + len <= icc.Length ? icc.Slice((int)off, (int)len) : default;
        }

        return default;
    }

    private static double S15(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadInt32BigEndian(b) / 65536.0;

    private static bool Xyz(ReadOnlySpan<byte> icc, ReadOnlySpan<byte> sig, double x, double y, double z)
    {
        var t = Tag(icc, sig);
        return t.Length >= 20 && t[..4].SequenceEqual("XYZ "u8)
            && Math.Abs(S15(t[8..]) - x) <= XyzTol && Math.Abs(S15(t[12..]) - y) <= XyzTol && Math.Abs(S15(t[16..]) - z) <= XyzTol;
    }

    private static double SrgbEotf(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

    private static bool Trc(ReadOnlySpan<byte> icc, ReadOnlySpan<byte> sig)
    {
        var t = Tag(icc, sig);
        if (t.Length < 12) return false;
        var worst = 0.0;
        if (t[..4].SequenceEqual("curv"u8))
        {
            var n = BinaryPrimitives.ReadUInt32BigEndian(t[8..]);
            if (n < 2 || n > (uint)((t.Length - 12) / 2)) return false;
            var table = t[12..];
            for (var i = 0; i <= 16; i++)
            {
                var v = i / 16.0;
                var pos = v * (n - 1);
                var i0 = (int)Math.Floor(pos);
                var i1 = (int)Math.Min(i0 + 1, n - 1);
                var a = BinaryPrimitives.ReadUInt16BigEndian(table[(i0 * 2)..]) / 65535.0;
                var b = BinaryPrimitives.ReadUInt16BigEndian(table[(i1 * 2)..]) / 65535.0;
                worst = Math.Max(worst, Math.Abs(a + (b - a) * (pos - i0) - SrgbEotf(v)));
            }

            return worst <= CurveTol;
        }

        if (!t[..4].SequenceEqual("para"u8)) return false;
        var type = BinaryPrimitives.ReadUInt16BigEndian(t[8..]);
        var count = type switch { 0 => 1, 1 => 3, 2 => 4, 3 => 5, 4 => 7, _ => 0 };
        if (count == 0 || t.Length < 12 + count * 4) return false;
        Span<double> p = stackalloc double[7];
        for (var i = 0; i < count; i++) p[i] = S15(t[(12 + i * 4)..]);
        double g = p[0], pa = p[1], pb = p[2], pc = p[3], pd = p[4], pe = p[5], pf = p[6];
        for (var i = 0; i <= 16; i++)
        {
            var v = i / 16.0;
            var y = type switch
            {
                0 => Math.Pow(v, g),
                1 => v >= -pb / pa ? Math.Pow(pa * v + pb, g) : 0,
                2 => v >= -pb / pa ? Math.Pow(pa * v + pb, g) + pc : pc,
                3 => v >= pd ? Math.Pow(pa * v + pb, g) : pc * v,
                _ => v >= pd ? Math.Pow(pa * v + pb, g) + pe : pc * v + pf,
            };
            if (double.IsNaN(y) || Math.Abs(y - SrgbEotf(v)) > CurveTol) return false;
        }

        return true;
    }
}
