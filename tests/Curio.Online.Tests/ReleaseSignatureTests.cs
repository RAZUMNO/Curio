using System.Security.Cryptography;
using Curio.Online.Updates;

namespace Curio.Online.Tests;

public sealed class ReleaseSignatureTests
{
    private static readonly byte[] List = """{"Assets":[]}"""u8.ToArray();

    [Fact]
    public void The_everyday_key_and_the_spare_are_both_accepted()
    {
        using var everyday = new TestKey();
        using var spare = new TestKey();
        string[] keys = [everyday.Public, spare.Public];

        Assert.True(ReleaseSignature.IsValid(List, everyday.Sign(List), keys));
        Assert.True(ReleaseSignature.IsValid(List, spare.Sign(List), keys));
        // The signature file may end in a line break.
        Assert.True(ReleaseSignature.IsValid(List, everyday.Sign(List) + "\r\n", keys));
    }

    [Fact]
    public void A_broken_key_does_not_stop_the_next_one()
    {
        using var key = new TestKey();
        var offCurve = Convert.FromBase64String(key.Public);
        offCurve[^1] ^= 1;

        Assert.True(ReleaseSignature.IsValid(List, key.Sign(List), ["x", Convert.ToBase64String(offCurve), key.Public]));
    }

    [Fact]
    public void A_missing_signature_or_key_does_not_fit_and_never_throws()
    {
        using var key = new TestKey();

        Assert.False(ReleaseSignature.IsValid(List, null!, [key.Public]));
        Assert.False(ReleaseSignature.IsValid(List, key.Sign(List), [null!]));
        Assert.True(ReleaseSignature.IsValid(List, key.Sign(List), [null!, key.Public]));
    }

    [Fact]
    public void Another_key_is_refused()
    {
        using var ours = new TestKey();
        using var other = new TestKey();

        Assert.False(ReleaseSignature.IsValid(List, other.Sign(List), [ours.Public]));
    }

    [Fact]
    public void One_changed_byte_is_refused()
    {
        using var key = new TestKey();
        var signature = key.Sign(List);
        for (var i = 0; i < List.Length; i++)
        {
            var changed = (byte[])List.Clone();
            changed[i] ^= 1;
            Assert.False(ReleaseSignature.IsValid(changed, signature, [key.Public]), $"byte {i}");
        }
    }

    [Theory]
    [InlineData("", "good")]
    [InlineData("x", "good")]
    [InlineData("63 bytes", "good")]
    [InlineData("65 bytes", "good")]
    [InlineData("zeros", "good")]
    [InlineData("DER", "good")]
    [InlineData("good", "")]
    [InlineData("good", "x")]
    [InlineData("good", "key and more")]
    [InlineData("good", "off the curve")]
    [InlineData("good", "P-384")]
    [InlineData("good", "another curve of 256 bits")]
    public void A_malformed_signature_or_key_is_false_and_never_throws(string signature, string key)
    {
        // The key that signs is the one that is handed over, so only what is named here is wrong.
        using var signer = new TestKey(key switch
        {
            "P-384" => ECCurve.NamedCurves.nistP384,
            "another curve of 256 bits" => ECCurve.NamedCurves.brainpoolP256r1,
            _ => null,
        });
        var good = signer.SignatureBytes(List);
        var text = signature switch
        {
            "63 bytes" => Convert.ToBase64String(good.AsSpan(0, 63)),
            "65 bytes" => Convert.ToBase64String([.. good, 0]),
            "zeros" => Convert.ToBase64String(new byte[64]),
            "DER" => Convert.ToBase64String(signer.SignatureBytes(List, DSASignatureFormat.Rfc3279DerSequence)),
            "good" => Convert.ToBase64String(good),
            _ => signature,
        };
        var publicKey = Convert.FromBase64String(signer.Public);
        var keyText = key switch
        {
            "key and more" => Convert.ToBase64String([.. publicKey, 0]),
            "off the curve" => Convert.ToBase64String([.. publicKey[..^1], (byte)(publicKey[^1] ^ 1)]),
            "" or "x" => key,
            _ => signer.Public,
        };

        Assert.False(ReleaseSignature.IsValid(List, text, [keyText]));
    }

    [Fact]
    public void Without_keys_nothing_is_accepted()
    {
        using var key = new TestKey();

        Assert.False(ReleaseSignature.IsValid(List, key.Sign(List), []));
    }
}
