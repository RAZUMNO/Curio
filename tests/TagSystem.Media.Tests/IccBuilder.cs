using System.Buffers.Binary;
using System.Text;

namespace TagSystem.Media.Tests;

/// <summary>Builds minimal matrix/TRC ICC profiles (the seven tags the sRGB classifier reads).</summary>
public static class IccBuilder
{
    public static readonly double[] SrgbRed = [0.4361, 0.2225, 0.0139];
    public static readonly double[] SrgbGreen = [0.3851, 0.7169, 0.0971];
    public static readonly double[] SrgbBlue = [0.1431, 0.0606, 0.7141];
    public static readonly double[] D50 = [0.9642, 1.0, 0.8249];
    public static readonly double[] D65 = [0.9505, 1.0, 1.0890];

    public static double SrgbEotf(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

    /// <summary>A <c>curv</c> table tag of <paramref name="n"/> entries; <paramref name="shape"/> maps v in 0..1 to the entry.</summary>
    public static byte[] Curv(int n, Func<double, double> shape)
    {
        var t = new byte[12 + n * 2];
        "curv"u8.CopyTo(t);
        BinaryPrimitives.WriteUInt32BigEndian(t.AsSpan(8), (uint)n);
        for (var i = 0; i < n; i++)
        {
            var y = Math.Clamp(shape(i / (double)(n - 1)), 0, 1);
            BinaryPrimitives.WriteUInt16BigEndian(t.AsSpan(12 + i * 2), (ushort)Math.Round(y * 65535));
        }

        return t;
    }

    public static byte[] SrgbCurv() => Curv(1024, SrgbEotf);

    /// <summary>A <c>para</c> tag of the given function type with s15Fixed16 parameters.</summary>
    public static byte[] Para(ushort type, params double[] p)
    {
        var t = new byte[12 + p.Length * 4];
        "para"u8.CopyTo(t);
        BinaryPrimitives.WriteUInt16BigEndian(t.AsSpan(8), type);
        for (var i = 0; i < p.Length; i++) BinaryPrimitives.WriteInt32BigEndian(t.AsSpan(12 + i * 4), (int)Math.Round(p[i] * 65536));
        return t;
    }

    public static byte[] SrgbPara4(double f = 0) => Para(4, 2.4, 1 / 1.055, 0.055 / 1.055, 1 / 12.92, 0.04045, 0, f);

    public static byte[] Xyz(double[] v)
    {
        var t = new byte[20];
        "XYZ "u8.CopyTo(t);
        for (var i = 0; i < 3; i++) BinaryPrimitives.WriteInt32BigEndian(t.AsSpan(8 + i * 4), (int)Math.Round(v[i] * 65536));
        return t;
    }

    public static byte[] Build(double[] r, double[] g, double[] b, double[] white, byte[] trc, bool acsp = true)
    {
        var tags = new (string Sig, byte[] Data)[]
        {
            ("rXYZ", Xyz(r)), ("gXYZ", Xyz(g)), ("bXYZ", Xyz(b)), ("wtpt", Xyz(white)),
            ("rTRC", trc), ("gTRC", trc), ("bTRC", trc),
        };
        var dataStart = 128 + 4 + tags.Length * 12;
        var size = dataStart + tags.Sum(t => (t.Data.Length + 3) & ~3);
        var icc = new byte[size];
        BinaryPrimitives.WriteUInt32BigEndian(icc, (uint)size);
        if (acsp) "acsp"u8.CopyTo(icc.AsSpan(36));
        BinaryPrimitives.WriteUInt32BigEndian(icc.AsSpan(128), (uint)tags.Length);
        var off = dataStart;
        for (var i = 0; i < tags.Length; i++)
        {
            var e = 132 + i * 12;
            Encoding.ASCII.GetBytes(tags[i].Sig, icc.AsSpan(e));
            BinaryPrimitives.WriteUInt32BigEndian(icc.AsSpan(e + 4), (uint)off);
            BinaryPrimitives.WriteUInt32BigEndian(icc.AsSpan(e + 8), (uint)tags[i].Data.Length);
            tags[i].Data.CopyTo(icc, off);
            off += (tags[i].Data.Length + 3) & ~3;
        }

        return icc;
    }

    public static byte[] Srgb(double[]? r = null, double[]? white = null, byte[]? trc = null, bool acsp = true) =>
        Build(r ?? SrgbRed, SrgbGreen, SrgbBlue, white ?? D50, trc ?? SrgbCurv(), acsp);
}
