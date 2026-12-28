using System.Text;
using System.Text.Json;
using Curio.Core.Updates;

namespace Curio.Online.Updates;

/// <summary>A newer version of Curio: its signed list, and where the package is.</summary>
/// <param name="Test">GitHub shows it as a test version (a pre-release). Not signed, as all that GitHub says.</param>
public sealed record ReleaseOffer(SignedList List, Uri Package, bool Test);

/// <summary>What GitHub's list of releases says to a running copy.</summary>
/// <param name="Offer">A newer version, or null.</param>
/// <param name="InstalledIsTest">
/// The running version is shown there as a test version; null when its release is not in the answer. Not signed either:
/// it decides only which signed version is offered.
/// </param>
public sealed record ReleaseAnswer(ReleaseOffer? Offer, bool? InstalledIsTest);

/// <summary>
/// The releases of Curio on GitHub (MU spec §5, §7.1). What GitHub says is not signed: it only tells where to look, and
/// only what the signed list says is believed.
/// </summary>
/// <param name="handler">
/// Must not follow redirects (<c>AllowAutoRedirect = false</c>), so that each one is checked here, and must keep no cookies
/// and carry no credentials: GitHub is told nothing about the user.
/// </param>
/// <param name="time">The clock of the time limits (<see cref="TimeProvider.System"/> when null; tests pass their own).</param>
public sealed class ReleaseFeed(
    HttpMessageHandler handler, Version current, IReadOnlyList<string> keys, TimeProvider? time = null)
{
    public const string Repository = "RAZUMNO/Curio";

    private const int MaxAnswerBytes = 2 * 1024 * 1024;
    private const string ListName = "releases.win.json";
    private const string SignatureName = ListName + ".sig";

    // Enough that test versions do not push the last released one out of the answer: it would look withdrawn.
    private static readonly Uri Releases = new($"https://api.github.com/repos/{Repository}/releases?per_page=30");

    private readonly HttpsFetch _fetch = new(handler, ReleaseVersion.Text(current), time ?? TimeProvider.System);

    /// <summary>
    /// The handler the app gives to this feed: no redirect by itself, no cookie, no credentials, and the proxy that Windows
    /// is set to use.
    /// </summary>
    public static SocketsHttpHandler NewHandler() => new() { AllowAutoRedirect = false, UseCookies = false };

    /// <summary>The page about a version, for the browser.</summary>
    public static Uri Page(Version version) =>
        new($"https://github.com/{Repository}/releases/tag/v{ReleaseVersion.Text(version)}");

    /// <summary>The highest version that is newer than this one and has all its files, if there is one.</summary>
    /// <param name="tests">
    /// Whether test versions count. Null: nobody chose. A running test version then gets the finished version that is newer
    /// than it, and test versions only while there is none; a finished one gets finished versions.
    /// </param>
    /// <param name="knownTest">Whether it was a test version when last seen: counts where the answer does not list it.</param>
    /// <exception cref="UpdateException">GitHub could not be asked, or what it gave is not a release of ours.</exception>
    public async Task<ReleaseAnswer> FindAsync(bool? tests, bool knownTest, CancellationToken ct)
    {
        var answer = await _fetch.BytesAsync(Releases, MaxAnswerBytes, "application/vnd.github+json", ct);
        var (release, installedIsTest) = Pick(answer, tests, knownTest);
        if (release is null) return new ReleaseAnswer(null, installedIsTest);

        var list = await _fetch.BytesAsync(release.List, SignedList.MaxListBytes, null, ct);
        var signature = await _fetch.BytesAsync(release.Signature, SignedList.MaxSignatureBytes, null, ct);
        var signed = SignedList.Read(list, Encoding.ASCII.GetString(signature), keys);

        // Else an old list of ours, hung on a new tag, would pass as news.
        return signed.Version == release.Version
            ? new ReleaseAnswer(new ReleaseOffer(signed, release.Package, release.Test), installedIsTest)
            : throw new UpdateException(UpdateProblem.Unreadable);
    }

    /// <summary>
    /// Writes the package to <paramref name="file"/>. When this does not end well, the file is not left there.
    /// </summary>
    public Task DownloadAsync(ReleaseOffer offer, string file, IProgress<int>? progress, CancellationToken ct) =>
        _fetch.FileAsync(offer.Package, file, offer.List.Size, offer.List.Sha256, progress, ct);

    // What is offered of the answer, always newer than this one, and what it says about this one.
    private (Release? Offered, bool? InstalledIsTest) Pick(byte[] answer, bool? tests, bool knownTest)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(answer);
        }
        catch (JsonException e)
        {
            throw new UpdateException(UpdateProblem.Unreadable, e);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new UpdateException(UpdateProblem.Unreadable);
            }

            Release? highest = null, finished = null;
            foreach (var element in document.RootElement.EnumerateArray())
            {
                try
                {
                    if (Read(element) is not { } release || release.Version <= current) continue;
                    if (highest is null || release.Version > highest.Version) highest = release;
                    if (!release.Test && (finished is null || release.Version > finished.Version)) finished = release;
                }
                catch (InvalidOperationException)
                {
                    // Text that is no text (half of a surrogate pair): this release is passed over.
                }
            }

            var installedIsTest = document.RootElement.EnumerateArray().Select(Mark).FirstOrDefault(mark => mark is not null);
            var offered = tests switch
            {
                true => highest,
                false => finished,
                null => finished ?? (installedIsTest ?? knownTest ? highest : null),
            };
            return (offered, installedIsTest);
        }
    }

    // Whether this is the release of the running version, and then its mark. Its files do not matter here.
    private bool? Mark(JsonElement release)
    {
        try
        {
            return release.ValueKind == JsonValueKind.Object
                && release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.False
                && release.TryGetProperty("prerelease", out var prerelease)
                && prerelease.ValueKind is JsonValueKind.True or JsonValueKind.False
                && Tagged(release) == current
                    ? prerelease.ValueKind == JsonValueKind.True
                    : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static Version? Tagged(JsonElement release) =>
        Text(release, "tag_name") is ['v', .. var number] ? ReleaseVersion.Parse(number) : null;

    // Null for a release that is not for us, or is not as GitHub describes one.
    private static Release? Read(JsonElement release)
    {
        if (release.ValueKind != JsonValueKind.Object
            || !release.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False
            || !release.TryGetProperty("prerelease", out var prerelease)
            || prerelease.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || Tagged(release) is not { } version
            || !release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var package = SignedList.PackageName(version);
        Uri? list = null, signature = null, download = null;
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object
                || !Uri.TryCreate(Text(asset, "browser_download_url"), UriKind.Absolute, out var address)
                || address.Scheme != Uri.UriSchemeHttps)
            {
                continue;
            }

            var name = Text(asset, "name");
            if (name == ListName) list = address;
            else if (name == SignatureName) signature = address;
            else if (name == package) download = address;
        }

        if (list is null || signature is null || download is null) return null;
        return new Release(version, list, signature, download, prerelease.ValueKind == JsonValueKind.True);
    }

    private static string? Text(JsonElement of, string name) =>
        of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private sealed record Release(Version Version, Uri List, Uri Signature, Uri Package, bool Test);
}
