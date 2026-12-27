using System.Security.Cryptography;
using Curio.Online.Updates;

namespace Curio.Online.Tests;

/// <summary>The keys built into the app. A broken one would only show when a release no installed Curio accepts.</summary>
public sealed class ReleaseKeysTests
{
    [Fact]
    public void There_are_two_the_everyday_key_and_the_spare()
    {
        Assert.Equal(2, ReleaseKeys.All.Count);
        Assert.Equal(2, ReleaseKeys.All.Distinct().Count());
    }

    [Fact]
    public void Each_is_a_P256_public_key_and_nothing_more()
    {
        Assert.NotEmpty(ReleaseKeys.All);
        Assert.All(ReleaseKeys.All, text =>
        {
            var bytes = Convert.FromBase64String(text);
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(bytes, out var read);

            Assert.Equal(bytes.Length, read);
            // By the object identifier: what .NET calls the curve differs between Windows and Linux.
            Assert.Equal("1.2.840.10045.3.1.7", key.ExportParameters(includePrivateParameters: false).Curve.Oid.Value);
        });
    }

    [Fact]
    public void A_list_signed_by_another_key_is_refused()
    {
        using var other = new TestKey();
        var list = """{"Assets":[]}"""u8.ToArray();

        var e = Assert.Throws<UpdateException>(() => SignedList.Read(list, other.Sign(list), ReleaseKeys.All));

        Assert.Equal(UpdateProblem.NotSigned, e.Problem);
    }
}
