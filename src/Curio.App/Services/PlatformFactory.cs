using Curio.Core.Import;
using Curio.Core.Time;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Media.Files;
using Curio.Media.Imaging;
using Curio.Media.Platform;
using Curio.Media.Previews;
using Curio.Media.Video;

namespace Curio.App.Services;

/// <summary>Builds the real <see cref="PlatformServices"/> and the media services of an open library.</summary>
public static class PlatformFactory
{
    /// <summary>
    /// A developer run, which has no ffmpeg build embedded (no manifest, so nothing to hash-check against), may name a folder with
    /// ffmpeg and ffprobe in this environment variable (the tests do). It is ignored when a manifest is embedded: the shipped
    /// app always has one and never looks anywhere but next to itself.
    /// </summary>
    public const string DeveloperFfmpegVariable = "CURIO_FFMPEG_DIR";

    /// <summary>The Windows services (the Linux ones in development), with the folder the app runs from.</summary>
    /// <param name="programFolder">Where Curio is installed; null for a copy that was not.</param>
    public static PlatformServices CreateDefault(string? programFolder = null) =>
        new(SystemClock.Instance, new FileStore(), RecycleBinFactory.Create(), new SyncFolderDetector(new WindowsKnownClientRoots()), new FreeSpace(), AppContext.BaseDirectory,
            Services.AppVersion.Text, programFolder);

    /// <summary>
    /// Finds the bundled ffmpeg for this app (blocking: it hashes both exes, so call it on a worker thread). The build copies
    /// them next to the app (<c>Curio.App.csproj</c>), so that is where the shipped app looks, and hash-checks them against
    /// the manifest embedded in <c>Curio.Media</c> (<see cref="FfmpegStatus.Tampered"/> when they differ). Without an embedded
    /// manifest nothing can be checked: the result is <see cref="FfmpegStatus.Missing"/>, unless <paramref name="developerFolder"/>
    /// names a folder (see <see cref="DeveloperFfmpegVariable"/>), whose exes are used as they are.
    /// </summary>
    internal static FfmpegTools LocateFfmpeg(string appFolder, FfmpegManifest? embedded, string? developerFolder)
    {
        if (embedded is not null) return FfmpegTools.Locate(appFolder, embedded);
        return string.IsNullOrEmpty(developerFolder) ? FfmpegTools.Unavailable(appFolder) : FfmpegTools.Locate(developerFolder, null);
    }

    /// <summary>
    /// The analyzer and thumbnail maker of <paramref name="session"/>: one memory gate and one quarantine marker for all of
    /// them, and, only while ffmpeg is <see cref="FfmpegStatus.Ready"/>, one video probe and one
    /// <see cref="FfmpegImageDecoder"/> that both the analyzer and the maker use (so the analysis capability names the ffmpeg
    /// build once). <paramref name="ffmpeg"/> is the status found.
    /// </summary>
    public static MediaServices CreateMedia(LibrarySession session, PlatformServices platform, out FfmpegStatus ffmpeg)
    {
        ArgumentNullException.ThrowIfNull(platform);
        var tools = LocateFfmpeg(platform.AppFolder, FfmpegManifest.Embedded, Environment.GetEnvironmentVariable(DeveloperFfmpegVariable));
        return CreateMedia(session, platform, tools, out ffmpeg);
    }

    internal static MediaServices CreateMedia(LibrarySession session, PlatformServices platform, FfmpegTools tools, out FfmpegStatus ffmpeg)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(tools);
        ffmpeg = tools.Status;
        var gate = new DecodeMemoryGate();
        var marker = new QuarantineMarkers(session.Layout, platform.Files);
        IVideoProbe? video = null;
        FfmpegImageDecoder? fallback = null;
        FfmpegTools? usable = null;
        var runner = new ProcessRunner();
        if (tools.Status == FfmpegStatus.Ready)
        {
            video = new VideoProbe(tools, runner, () => session.Settings.PixelLimit);
            fallback = new FfmpegImageDecoder(tools, runner);
            usable = tools;
        }

        var analyzer = new MediaAnalyzer(gate, marker, video, fallback);
        var thumbnails = new ThumbnailMaker(gate, marker, video, fallback,
            pixelLimit: () => session.Settings.PixelLimit, animationWorkCap: () => session.Settings.AnimationWorkCap);
        var loops = new PreviewLoopMaker(gate, marker, usable, runner,
            pixelLimit: () => session.Settings.PixelLimit, animationWorkCap: () => session.Settings.AnimationWorkCap);
        return new MediaServices(analyzer, thumbnails, video, usable, loops);
    }
}
