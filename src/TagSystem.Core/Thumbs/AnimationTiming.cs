namespace TagSystem.Core.Thumbs;

/// <summary>
/// How long an animation's frame is on screen. The one rule for every place that maps a time to a frame or plays an
/// animation: the frame picked for a thumbnail time (<see cref="IThumbnailMaker"/>), the grid preview loops, grid playback
/// and "Make a thumbnail" (plan Tasks 22, 23 and 24 use this helper too), so that a chosen frame is the one the user saw.
/// The pixel hash keeps the file's raw delays.
/// </summary>
public static class AnimationTiming
{
    /// <summary>Delays of at most this many milliseconds are shown for <see cref="TinyDelayShownMs"/>.</summary>
    public const int TinyDelayMaxMs = 10;

    /// <summary>How long browsers show a frame with a tiny (or zero, or negative) delay.</summary>
    public const int TinyDelayShownMs = 100;

    /// <summary>
    /// The browser convention: a frame whose raw delay is <see cref="TinyDelayMaxMs"/> ms or less (a GIF's 0 or 1
    /// centisecond) is shown for <see cref="TinyDelayShownMs"/> ms; any longer delay as it is.
    /// </summary>
    public static int EffectiveDelayMs(int rawMs) => rawMs <= TinyDelayMaxMs ? TinyDelayShownMs : rawMs;
}
