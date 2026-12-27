using System.Text;
using Curio.Online.Updates;

namespace Curio.Online.Tests;

public sealed class SignedListTests : IDisposable
{
    private const string Hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly TestKey _key = new();

    public void Dispose() => _key.Dispose();

    private static string Asset(string id = "CurioApp", string version = "1.2.3", string type = "Full",
        string? file = null, string size = "1000", string sha = Hash) =>
        $$"""{"PackageId":"{{id}}","Version":"{{version}}","Type":"{{type}}","FileName":"{{file ?? $"CurioApp-{version}-full.nupkg"}}","SHA1":"00","SHA256":"{{sha}}","Size":{{size}}}""";

    private static string Of(params string[] assets) => $$"""{"Assets":[{{string.Join(",", assets)}}]}""";

    private SignedList Read(byte[] list) => SignedList.Read(list, _key.Sign(list), [_key.Public]);

    private UpdateProblem Problem(byte[] list, string signature, IReadOnlyList<string> keys) =>
        Assert.Throws<UpdateException>(() => SignedList.Read(list, signature, keys)).Problem;

    // Whoever reads the two files, from GitHub or from the disk, takes no more than this.
    [Fact]
    public void The_list_and_its_signature_have_a_size_limit()
    {
        Assert.Equal(64 * 1024, SignedList.MaxListBytes);
        Assert.Equal(1024, SignedList.MaxSignatureBytes);
    }

    [Fact]
    public void A_good_list_is_read()
    {
        var bytes = Encoding.UTF8.GetBytes(Of(Asset(type: "Delta", file: "CurioApp-1.2.3-delta.nupkg"), Asset()));
        var signature = _key.Sign(bytes);

        var list = SignedList.Read(bytes, signature, [_key.Public]);

        Assert.Equal((new Version(1, 2, 3), "CurioApp-1.2.3-full.nupkg", 1000L, Hash.ToUpperInvariant()),
            (list.Version, list.FileName, list.Size, list.Sha256));
        Assert.Equal((bytes, signature), (list.Bytes, list.Signature));
    }

    [Fact]
    public void A_byte_order_mark_and_unknown_fields_are_no_problem()
    {
        var json = """{"New":1,"Assets":[""" + Asset().Replace("{", """{"Notes":{"a":[]},""") + "]}";

        Assert.Equal(new Version(1, 2, 3), Read([.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(json)]).Version);
    }

    [Fact]
    public void The_largest_package_is_500_MB()
    {
        Assert.Equal(500 * 1024 * 1024, SignedList.MaxPackageBytes);
        Assert.Equal(SignedList.MaxPackageBytes, Read(Encoding.UTF8.GetBytes(Of(Asset(size: "524288000")))).Size);
    }

    [Fact]
    public void The_signature_is_checked_before_the_list_is_read()
    {
        using var other = new TestKey();
        var broken = "{ not JSON"u8.ToArray();

        Assert.Equal(UpdateProblem.NotSigned, Problem(broken, other.Sign(broken), [_key.Public]));
        Assert.Equal(UpdateProblem.NotSigned, Problem(broken, "", [_key.Public]));
        Assert.Equal(UpdateProblem.NotSigned, Problem(broken, _key.Sign(broken), []));
        Assert.Equal(UpdateProblem.Unreadable, Problem(broken, _key.Sign(broken), [_key.Public]));
    }

    public static TheoryData<string> Unfit => new(
        Of(Asset(), Asset()),
        Of(Asset(), Asset(version: "1.2.4")),
        Of(Asset(), Asset(id: "Other")),
        Of(Asset(id: "Curio")),
        Of(Asset(id: "curioapp")),
        Of(Asset(type: "Delta")),
        Of(Asset(file: "..\\\\x.nupkg")),
        Of(Asset(file: "CurioApp-1.2.4-full.nupkg")),
        Of(Asset(file: "curioapp-1.2.3-full.nupkg")),
        Of(Asset(size: "0")),
        Of(Asset(size: "-1")),
        Of(Asset(size: "524288001")),
        Of(Asset(size: "525336576")),
        Of(Asset(size: "\"1000\"")),
        Of(Asset(size: "1e30")),
        Of(Asset(sha: "0123")),
        Of(Asset(sha: Hash + "0")),
        Of(Asset(sha: "g" + Hash[1..])),
        Of(Asset(version: "1.2.3-x")),
        Of(Asset(version: "1.2")),
        Of("null"),
        Of("{}"),
        Of(),
        // Every entry is a whole package or a part of one, also beside the one that would do.
        Of(Asset(type: "full"), Asset()),
        Of(Asset(type: "Patch", file: "x.nupkg"), Asset()),
        Of(Asset().Replace("\"Type\":\"Full\",", ""), Asset()),
        Of("null", Asset()),
        // Said twice: which of the two counts must not be a matter of the reader.
        $$"""{"Assets":[{{Asset()}}],"Assets":[{{Asset()}}]}""",
        Of(Asset().Replace("\"Size\":", "\"Size\":1000,\"Size\":")),
        "{}",
        "[]",
        "null",
        "",
        "{ not JSON",
        "<html>Sign in to the hotel network</html>");

    [Theory]
    [MemberData(nameof(Unfit))]
    public void A_signed_list_that_does_not_fit_is_unreadable(string list)
    {
        var bytes = Encoding.UTF8.GetBytes(list);

        Assert.Equal(UpdateProblem.Unreadable, Problem(bytes, _key.Sign(bytes), [_key.Public]));
    }

    [Fact]
    public void Broken_text_inside_a_signed_list_is_unreadable()
    {
        var bytes = Encoding.UTF8.GetBytes(Of(Asset(id: "?")));
        bytes[Array.IndexOf(bytes, (byte)'?')] = 0xFF;

        Assert.Equal(UpdateProblem.Unreadable, Problem(bytes, _key.Sign(bytes), [_key.Public]));
    }
}
