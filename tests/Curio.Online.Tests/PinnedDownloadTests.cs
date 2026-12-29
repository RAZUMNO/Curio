using System.Net;
using System.Security.Cryptography;
using Curio.Online.Downloads;
using Curio.Online.Updates;

namespace Curio.Online.Tests;

public sealed class PinnedDownloadTests : IDisposable
{
    private const string Address = "https://example.test/fonts/font.ttf";

    private static readonly byte[] Bytes = [.. Enumerable.Range(0, 200_000).Select(i => (byte)i)];

    private static readonly PinnedFile What =
        new(new Uri(Address), Bytes.Length, Convert.ToHexString(SHA256.HashData(Bytes)).ToLowerInvariant());

    private readonly FakeGitHub _server = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("curio-pinned-").FullName;

    public void Dispose()
    {
        _server.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Target => Path.Combine(_dir, "fonts", "font.ttf");

    private PinnedDownload Download() => new(_server, new Version(1, 2, 3), new FakeTime());

    private string[] Left => Directory.Exists(Path.GetDirectoryName(Target))
        ? Directory.GetFiles(Path.GetDirectoryName(Target)!)
        : [];

    [Theory]
    [InlineData("right", null)]
    [InlineData("one byte other", UpdateProblem.Damaged)]
    [InlineData("too short", UpdateProblem.Damaged)]
    [InlineData("too long", UpdateProblem.Damaged)]
    [InlineData("empty 200", UpdateProblem.Damaged)]
    [InlineData("404", UpdateProblem.Server)]
    [InlineData("redirect to http", UpdateProblem.Server)]
    public async Task Only_the_pinned_file_is_kept(string answer, UpdateProblem? problem)
    {
        var other = Bytes.ToArray();
        other[1000] ^= 1;
        switch (answer)
        {
            case "right": _server.Answer(Address, Bytes); break;
            case "one byte other": _server.Answer(Address, other); break;
            case "too short": _server.Answer(Address, Bytes[..^1]); break;
            case "too long": _server.Answer(Address, [.. Bytes, 0]); break;
            case "empty 200": _server.Answer(Address, []); break;
            case "404": break;
            default:
                _server.Answer(Address, () => new HttpResponseMessage(HttpStatusCode.Found)
                {
                    Headers = { Location = new Uri("http://example.test/fonts/font.ttf") },
                });
                break;
        }

        var fetch = Download().FetchAsync(What, Target, Ct);

        if (problem is null)
        {
            await fetch;
            Assert.Equal(Bytes, await File.ReadAllBytesAsync(Target, Ct));
            Assert.Equal([Target], Left);
        }
        else
        {
            Assert.Equal(problem, (await Assert.ThrowsAsync<UpdateException>(() => fetch)).Problem);
            Assert.Empty(Left);
        }
    }

    [Fact]
    public async Task The_request_says_only_curio_and_version()
    {
        _server.Answer(Address, Bytes);

        await Download().FetchAsync(What, Target, Ct);

        var request = Assert.Single(_server.Requests);
        Assert.Equal(Address, request.Address);
        var header = Assert.Single(request.Headers);
        Assert.Equal(("User-Agent", "Curio/1.2.3"), (header.Key, header.Value));
    }

    [Fact]
    public async Task A_file_that_is_already_there_is_replaced_only_by_the_right_one()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Target)!);
        await File.WriteAllBytesAsync(Target, [1, 2, 3], Ct);

        await Assert.ThrowsAsync<UpdateException>(() => Download().FetchAsync(What, Target, Ct));
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(Target, Ct));

        _server.Answer(Address, Bytes);
        await Download().FetchAsync(What, Target, Ct);
        Assert.Equal(Bytes, await File.ReadAllBytesAsync(Target, Ct));
    }

    [Fact]
    public async Task A_cancel_leaves_no_file()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        // Cancelled as the answer comes: the file is open for it by then.
        _server.Answer(Address, () =>
        {
            cancel.Cancel();
            return new HttpResponseMessage { Content = new ByteArrayContent(Bytes) };
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Download().FetchAsync(What, Target, cancel.Token));

        Assert.Empty(Left);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_made_is_a_disk_problem()
    {
        _server.Answer(Address, Bytes);
        // A file where the folder should be.
        await File.WriteAllBytesAsync(Path.Combine(_dir, "fonts"), [], Ct);

        var error = await Assert.ThrowsAsync<UpdateException>(() => Download().FetchAsync(What, Target, Ct));

        Assert.Equal(UpdateProblem.Disk, error.Problem);
    }
}
