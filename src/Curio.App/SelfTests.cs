using System.Globalization;
using Curio.App.Services;
using Curio.Core.Files;
using Curio.Core.Import;
using Curio.Core.Updates;
using Curio.Data.Search;
using Curio.Media.Imaging;
using Curio.Media.Platform;
using Curio.Media.Video;
using Curio.Online.Updates;
using NetVips;
using SkiaSharp;

namespace Curio.App;

/// <summary>
/// The <c>--self-test-…</c> command lines: proofs that the published NativeAOT app's native paths work, run by CI before any
/// window exists (no display needed). Success prints one line and gives 0; a failure prints a one-line reason to the error
/// writer and gives 1, or 2 for a wrong call and for missing or changed ffmpeg tools. The reason names no folder of this
/// machine beyond the arguments given.
/// </summary>
internal static class SelfTests
{
    private const int Failed = 1;
    private const int Unusable = 2;

    private const string VideoFixture = "tiny.mp4";

    /// <summary>True for any self-test command line, also a wrong one: none of them may open the window.</summary>
    public static bool Handles(string[] args) => args.Length > 0 && args[0].StartsWith("--self-test", StringComparison.Ordinal);

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken ct)
    {
        try
        {
            switch (args)
            {
                case ["--self-test-media", var image]:
                    await output.WriteLineAsync(await SelfTest.MediaAsync(image, ct).ConfigureAwait(false)).ConfigureAwait(false);
                    return 0;
                case ["--self-test-formats", var dir]:
                    foreach (var format in SelfTest.Formats(dir))
                    {
                        await output.WriteLineAsync(format.ToLine()).ConfigureAwait(false);
                    }

                    return 0;
                case ["--self-test-video", var dir]:
                    return await VideoAsync(dir, LocateBundledFfmpeg, output, error, ct).ConfigureAwait(false);
                case ["--self-test-thumbs"]:
                    return Thumbs(output, error);
                case ["--self-test-recycle", var dir]:
                    return Recycle(dir, output, error);
                case ["--self-test-tag-search"]:
                    await output.WriteLineAsync(TagSearchSelfTest.Run()).ConfigureAwait(false);
                    return 0;
                case ["--self-test-update-list", var list, var signature, .. var key] when key.Length <= 1:
                    return UpdateList(list, signature, key is [var file] ? file : null, output);
                default:
                    return Fail(error, Unusable, "usage: --self-test-media <png> | --self-test-formats <dir> | "
                        + "--self-test-video <dir> | --self-test-thumbs | --self-test-recycle <dir> | "
                        + "--self-test-tag-search | --self-test-update-list <list> <sig> [<public key file>]");
            }
        }
        catch (Exception e)
        {
            return Fail(error, Failed, $"{e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// Probes <c>tiny.mp4</c> in <paramref name="fixtures"/> and grabs its automatic frame with the tools
    /// <paramref name="locate"/> gives. Prints <c>duration=&lt;ms&gt; frame=&lt;w&gt;x&lt;h&gt;</c>.
    /// </summary>
    internal static async Task<int> VideoAsync(string fixtures, Func<FfmpegTools> locate, TextWriter output, TextWriter error,
        CancellationToken ct)
    {
        var tools = locate();
        if (tools.Status != FfmpegStatus.Ready)
        {
            return Fail(error, Unusable, tools.Status == FfmpegStatus.Tampered
                ? "the bundled ffmpeg or ffprobe was changed (its hash does not match the build)"
                : "the bundled ffmpeg or ffprobe is missing (or this build embeds no manifest of them)");
        }

        var video = Path.Combine(fixtures, VideoFixture);
        if (!File.Exists(video))
        {
            return Fail(error, Failed, $"{VideoFixture} is not in the given folder");
        }

        var probe = new VideoProbe(tools, new ProcessRunner());
        if (await probe.ProbeAsync(video, ct).ConfigureAwait(false) is not { DurationMs: { } duration })
        {
            return Fail(error, Failed, $"ffprobe gave no duration for {VideoFixture}");
        }

        var png = await probe.GrabFramePngAsync(video, VideoFrames.AutomaticFrameMs(duration), ThumbSide, ct).ConfigureAwait(false);
        var size = png is null ? SKImageInfo.Empty : SKBitmap.DecodeBounds(png);
        if (size.Width <= 0 || size.Height <= 0)
        {
            return Fail(error, Failed, $"ffmpeg gave no readable frame of {VideoFixture}");
        }

        await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
            $"duration={duration} frame={size.Width}x{size.Height}")).ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// Creates one file with a unique name in <paramref name="folder"/>, sends it to the Recycle Bin and checks that it is
    /// gone. Nothing else in the folder is touched. <paramref name="bin"/> is a test seam; without it this is Windows only.
    /// </summary>
    internal static int Recycle(string folder, TextWriter output, TextWriter error, IRecycleBin? bin = null)
    {
        if (bin is null)
        {
            if (!OperatingSystem.IsWindows())
            {
                return Fail(error, Failed, "the Recycle Bin self-test runs on Windows only");
            }

            bin = RecycleBinFactory.Create();
        }

        if (!Directory.Exists(folder))
        {
            return Fail(error, Failed, "the given folder does not exist");
        }

        var path = Path.Combine(Path.GetFullPath(folder), $"curio-recycle-selftest-{Guid.NewGuid():N}.tmp");
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
        {
            file.Write("Curio Recycle Bin self-test. Safe to delete."u8);
        }

        try
        {
            var result = bin.TryRecycle(path);
            var gone = !File.Exists(path);
            if (result != RecycleResult.Recycled || !gone)
            {
                return Fail(error, Failed, $"recycling gave {result} and the test file is {(gone ? "gone" : "still there")}");
            }

            output.WriteLine("recycled=ok");
            return 0;
        }
        finally
        {
            // Only ever the file made above.
            File.Delete(path);
        }
    }

    /// <summary>
    /// Checks a signed list of versions as an update would, with the built-in keys or the one in
    /// <paramref name="keyFile"/>. Nothing is downloaded or installed, so naming a key here trusts nobody.
    /// </summary>
    private static int UpdateList(string list, string signature, string? keyFile, TextWriter output)
    {
        IReadOnlyList<string> keys = keyFile is null ? ReleaseKeys.All : [File.ReadAllText(keyFile).Trim()];
        var read = SignedList.Read(File.ReadAllBytes(list), File.ReadAllText(signature), keys);
        output.WriteLine($"list=ok version={ReleaseVersion.Text(read.Version)}");
        return 0;
    }

    private const int ThumbSide = 256;

    /// <summary>A generated red and blue picture through the thumbnail encoder, read back as the grid reads loops (SkiaSharp).</summary>
    private static int Thumbs(TextWriter output, TextWriter error)
    {
        VipsSetup.EnsureInitialized();
        using var black = Image.Black(128, 192, bands: 3);
        using var red = black.NewFromImage(220, 30, 30);
        using var blue = black.NewFromImage(30, 30, 220);
        using var joined = red.Join(blue, Enums.Direction.Horizontal);
        using var picture = joined.Copy(interpretation: Enums.Interpretation.Srgb);

        var thumb = ThumbnailEncoder.Encode(picture);
        using var decoder = new WebpFrameDecoder(thumb.Data);
        using var bitmap = new SKBitmap(decoder.Width, decoder.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        decoder.Decode(0, bitmap);
        var (left, right) = (bitmap.GetPixel(32, 96), bitmap.GetPixel(224, 96));
        if ((decoder.Width, decoder.Height) != (256, 192) || left.Red < 180 || left.Blue > 70 || right.Blue < 180 || right.Red > 70)
        {
            return Fail(error, Failed, $"the decoded WebP is not the picture that was encoded ({decoder.Width}x{decoder.Height})");
        }

        output.WriteLine("webp=ok");
        return 0;
    }

    private static FfmpegTools LocateBundledFfmpeg() => PlatformFactory.LocateFfmpeg(AppContext.BaseDirectory,
        FfmpegManifest.Embedded, Environment.GetEnvironmentVariable(PlatformFactory.DeveloperFfmpegVariable));

    private static int Fail(TextWriter error, int code, string reason)
    {
        foreach (var (folder, name) in new[]
                 {
                     (AppContext.BaseDirectory, "<app>/"),
                     (Path.GetTempPath(), "<temp>/"),
                     (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "~"),
                 })
        {
            if (folder.Length > 1)
            {
                reason = reason.Replace(folder, name, StringComparison.OrdinalIgnoreCase);
            }
        }

        error.WriteLine(SelfTest.OneLine(reason));
        return code;
    }
}
