using TagSystem.Core.Hashing;

namespace TagSystem.Core.Tests;

public class Hash256Tests
{
    private const string Hex = "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f";

    [Fact]
    public void Hex_round_trips()
    {
        Assert.True(Hash256.TryParseHex(Hex, out var h));
        Assert.Equal(Hex, h.ToHex());
        Assert.Equal(Hex, Convert.ToHexStringLower(h.ToArray()));
        Assert.Equal(h, Hash256.FromBytes(h.ToArray()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("00")]
    [InlineData(" ")]
    [InlineData(null)]
    [InlineData("zz0102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f")]
    public void Parse_rejects_bad_input(string? s) => Assert.False(Hash256.TryParseHex(s, out _));

    [Fact]
    public void Md5_round_trips()
    {
        Assert.True(Md5Hash.TryParseHex("00112233445566778899AABBCCDDEEFF", out var m));
        Assert.Equal("00112233445566778899aabbccddeeff", m.ToHex());
    }

    [Fact]
    public void Parse_accepts_uppercase()
    {
        Assert.True(Hash256.TryParseHex(Hex.ToUpperInvariant(), out var h));
        Assert.Equal(Hex, h.ToHex());
    }

    [Fact]
    public void Zero_is_all_zero_bytes()
    {
        Assert.Equal(new byte[32], Hash256.Zero.ToArray());
        Assert.Equal(new byte[16], Md5Hash.Zero.ToArray());
    }

    [Fact]
    public void WriteTo_rejects_short_destination_without_partial_write()
    {
        Hash256.TryParseHex(Hex, out var h);
        var dest = new byte[31];
        Assert.Throws<ArgumentException>(() => h.WriteTo(dest));
        Assert.All(dest, b => Assert.Equal(0, b));

        Md5Hash.TryParseHex("00112233445566778899aabbccddeeff", out var m);
        var dest5 = new byte[15];
        Assert.Throws<ArgumentException>(() => m.WriteTo(dest5));
        Assert.All(dest5, b => Assert.Equal(0, b));
    }

    [Fact]
    public void FromBytes_rejects_wrong_length()
    {
        Assert.Throws<ArgumentException>(() => Hash256.FromBytes(new byte[31]));
        Assert.Throws<ArgumentException>(() => Md5Hash.FromBytes(new byte[17]));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(null)]
    [InlineData("0011")]
    [InlineData("zz112233445566778899aabbccddeeff")]
    [InlineData("00112233445566778899aabbccddeeff00")]
    public void Md5_parse_rejects_bad_input(string? s) => Assert.False(Md5Hash.TryParseHex(s, out _));
}
