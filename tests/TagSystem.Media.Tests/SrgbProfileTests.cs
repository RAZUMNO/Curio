using System.Buffers.Binary;
using System.Text;
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public class SrgbProfileTests
{
    [Fact] public void Libvips_srgb_is_standard() => Assert.True(SrgbProfile.IsStandardSrgb(TestImages.SrgbProfileBytes()));
    [Fact] public void Display_p3_is_not() => Assert.False(SrgbProfile.IsStandardSrgb(TestImages.DisplayP3ProfileBytes()));
    [Fact] public void Garbage_is_not() => Assert.False(SrgbProfile.IsStandardSrgb(new byte[200]));
    [Fact] public void Empty_is_not() => Assert.False(SrgbProfile.IsStandardSrgb([]));

    [Fact]
    public void Every_truncation_returns_false_without_throwing()
    {
        var p = TestImages.SrgbProfileBytes();
        for (var n = 0; n < p.Length; n += 7) Assert.False(SrgbProfile.IsStandardSrgb(p.AsSpan(0, n)));
    }

    [Fact]
    public void Hostile_tag_table_returns_false()
    {
        var p = TestImages.SrgbProfileBytes();
        var huge = (byte[])p.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(128), uint.MaxValue);
        Assert.False(SrgbProfile.IsStandardSrgb(huge));

        // Every tag entry gets an out-of-range offset / size in turn.
        var count = BinaryPrimitives.ReadInt32BigEndian(p.AsSpan(128));
        foreach (var field in new[] { 4, 8 })
            foreach (var bad in new uint[] { uint.MaxValue, int.MaxValue, (uint)p.Length })
                for (var i = 0; i < count; i++)
                {
                    var q = (byte[])p.Clone();
                    BinaryPrimitives.WriteUInt32BigEndian(q.AsSpan(132 + i * 12 + field), bad);
                    var required = Encoding.ASCII.GetString(q, 132 + i * 12, 4) is "rXYZ" or "gXYZ" or "bXYZ" or "wtpt" or "rTRC" or "gTRC" or "bTRC";
                    var result = SrgbProfile.IsStandardSrgb(q); // must not throw
                    if (required) Assert.False(result, $"tag {i} field {field} bad {bad}");
                }
    }

    [Fact]
    public void Curve_with_huge_entry_count_returns_false()
    {
        var p = TestImages.SrgbProfileBytes();
        var count = BinaryPrimitives.ReadInt32BigEndian(p.AsSpan(128));
        for (var i = 0; i < count; i++)
        {
            var e = 132 + i * 12;
            if (System.Text.Encoding.ASCII.GetString(p, e, 4) != "rTRC") continue;
            var off = BinaryPrimitives.ReadInt32BigEndian(p.AsSpan(e + 4));
            BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(off + 8), uint.MaxValue);
        }

        Assert.False(SrgbProfile.IsStandardSrgb(p));
    }

    private static double[] Shift(double[] v, double dx) => [v[0] + dx, v[1], v[2]];

    private static byte[] Bump(double at, double by) =>
        IccBuilder.Curv(1024, v => IccBuilder.SrgbEotf(v) + (Math.Abs(v - at) < 0.03 ? by : 0));

    public static TheoryData<string, byte[], bool> Cases() => new()
    {
        { "curv 1024 sRGB", IccBuilder.Srgb(), true },
        { "curv sRGB +0.0035", IccBuilder.Srgb(trc: IccBuilder.Curv(1024, v => IccBuilder.SrgbEotf(v) + 0.0035)), true },
        { "curv sRGB +0.0045", IccBuilder.Srgb(trc: IccBuilder.Curv(1024, v => IccBuilder.SrgbEotf(v) + 0.0045)), false },
        { "curv off only mid-range", IccBuilder.Srgb(trc: Bump(0.5, 0.02)), false },
        { "curv 2 entries (linear)", IccBuilder.Srgb(trc: IccBuilder.Curv(2, v => v)), false },
        { "red x +0.0024", IccBuilder.Srgb(r: Shift(IccBuilder.SrgbRed, 0.0024)), true },
        { "red x +0.0026", IccBuilder.Srgb(r: Shift(IccBuilder.SrgbRed, 0.0026)), false },
        { "red x -0.0026", IccBuilder.Srgb(r: Shift(IccBuilder.SrgbRed, -0.0026)), false },
        { "D50 wtpt", IccBuilder.Srgb(white: IccBuilder.D50), true },
        { "D65 wtpt", IccBuilder.Srgb(white: IccBuilder.D65), true },
        { "other wtpt (illuminant A)", IccBuilder.Srgb(white: [1.0985, 1.0, 0.3558]), false },
        { "para 3 sRGB", IccBuilder.Srgb(trc: IccBuilder.Para(3, 2.4, 1 / 1.055, 0.055 / 1.055, 1 / 12.92, 0.04045)), true },
        { "para 4 sRGB", IccBuilder.Srgb(trc: IccBuilder.SrgbPara4()), true },
        { "para 0 gamma 2.2", IccBuilder.Srgb(trc: IccBuilder.Para(0, 2.2)), false },
        { "para 4 f = -0.002 (signed s15Fixed16)", IccBuilder.Srgb(trc: IccBuilder.SrgbPara4(-0.002)), true },
        { "para 4 f = 0.01", IccBuilder.Srgb(trc: IccBuilder.SrgbPara4(0.01)), false },
        { "negative primary component", IccBuilder.Srgb(r: [0.4361, 0.2225, -0.0139]), false },
        { "missing acsp", IccBuilder.Srgb(acsp: false), false },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Classifies_built_profiles(string name, byte[] icc, bool expected) =>
        Assert.True(expected == SrgbProfile.IsStandardSrgb(icc), name);
}
