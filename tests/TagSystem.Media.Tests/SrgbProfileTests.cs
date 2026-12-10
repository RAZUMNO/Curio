using System.Buffers.Binary;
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
                    SrgbProfile.IsStandardSrgb(q); // must not throw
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
}
