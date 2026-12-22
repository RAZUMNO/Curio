using System.Globalization;
using Curio.Core.Import;
using Curio.Core.Library;
using NetVips;

namespace Curio.Media.Imaging;

/// <summary>NativeAOT proofs of the media paths (ST-M1-4, spec §9.3), run by the published app before any window.</summary>
public static class SelfTest
{
    /// <summary>
    /// Runs the app's real analyzer on <paramref name="imagePath"/> and checks that the blocked libvips readers refuse to
    /// run. Gives <c>pixel=&lt;hex&gt; phash=&lt;hex&gt; t256=&lt;w&gt;x&lt;h&gt; blocked=ok</c>; throws when any of it is missing.
    /// </summary>
    public static async Task<string> MediaAsync(string imagePath, CancellationToken ct)
    {
        var path = Path.GetFullPath(imagePath);
        var sniffed = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        var defaults = new LibrarySettings();
        var limits = new AnalysisLimits(defaults.PixelLimit, defaults.AnimationWorkCap, defaults.LowDetailFloor);
        var analyzer = new MediaAnalyzer(new DecodeMemoryGate(), new NoMarker());

        var a = await analyzer.AnalyzeImageAsync(path, sniffed, limits, ct).ConfigureAwait(false);
        if (a is not { State: DecodeState.Ok, PixelHash: { } pixel, PHash: { } phash, Thumb: { } thumb })
        {
            throw new InvalidOperationException($"the analyzer gave state {a.State} without a pixel hash, pHash and thumbnail");
        }

        ConfirmBlockedLoaders();
        return string.Create(CultureInfo.InvariantCulture,
            $"pixel={pixel} phash={phash:x16} t256={thumb.Width}x{thumb.Height} blocked=ok");
    }

    /// <summary>
    /// Throws unless libvips refuses both a file-path SVG read and a loader outside <see cref="VipsSetup.AllowedLoaders"/>
    /// (the matrix reader, which libvips itself does not rate untrusted, so only the allowlist stops it).
    /// </summary>
    internal static void ConfirmBlockedLoaders()
    {
        VipsSetup.EnsureInitialized();
        var dir = Directory.CreateTempSubdirectory("curio-selftest-");
        try
        {
            var svg = Path.Combine(dir.FullName, "blocked.svg");
            File.WriteAllText(svg,
                "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"8\" height=\"8\"><rect width=\"8\" height=\"8\"/></svg>");
            var matrix = Path.Combine(dir.FullName, "blocked.mat");
            File.WriteAllText(matrix, "2 2\n1 2\n3 4\n");
            RequireRefused("an SVG read from a file path", () => Image.Svgload(svg));
            RequireRefused("an SVG opened by file name", () => Image.NewFromFile(svg));
            RequireRefused("a loader outside the allowlist", () => Image.NewFromFile(matrix));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    internal static void RequireRefused(string what, Func<Image> load)
    {
        try
        {
            using var image = load();
        }
        catch (VipsException)
        {
            return;
        }

        throw new InvalidOperationException($"libvips did not refuse {what}");
    }

    /// <summary>The self-test reads the app's own sample: there is no library file to quarantine.</summary>
    private sealed class NoMarker : IDecodeMarker, IDisposable
    {
        public IDisposable Enter(string key) => this;

        public void Dispose()
        {
        }
    }

    /// <summary>Collapses a multi-line libvips error (any line ending) into one line, keeping every part.</summary>
    public static string OneLine(string message) => string.Join(
        " | ",
        message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>Which sample formats the bundled libvips really decodes (spec §7.5).</summary>
    public static IReadOnlyList<FormatResult> Formats(string dir)
    {
        VipsSetup.EnsureInitialized();
        var results = new List<FormatResult>();
        foreach (var path in Directory.GetFiles(dir, "sample.*").Order(StringComparer.Ordinal))
        {
            var file = Path.GetFileName(path);
            try
            {
                using var image = Image.NewFromFile(path, access: Enums.Access.Sequential);
                _ = image.Avg();
                results.Add(new FormatResult(file, true, image.Get("vips-loader") as string, null));
            }
            catch (VipsException e)
            {
                results.Add(new FormatResult(file, false, null, OneLine(e.Message)));
            }
        }

        return results;
    }
}

public sealed record FormatResult(string File, bool Decodes, string? Loader, string? Error)
{
    /// <summary>The line printed by <c>--self-test-formats</c>, e.g. <c>sample.heic: ok heifload</c>.</summary>
    public string ToLine() => $"{File}: {(Decodes ? "ok " + Loader : "unsupported " + Error)}";
}
