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
    [InlineData("zz0102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f")]
    public void Parse_rejects_bad_input(string s) => Assert.False(Hash256.TryParseHex(s, out _));

    [Fact]
    public void Md5_round_trips()
    {
        Assert.True(Md5Hash.TryParseHex("00112233445566778899AABBCCDDEEFF", out var m));
        Assert.Equal("00112233445566778899aabbccddeeff", m.ToHex());
    }
}
