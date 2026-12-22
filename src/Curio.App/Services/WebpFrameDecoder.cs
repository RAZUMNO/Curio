using Curio.Core.Thumbs;
using SkiaSharp;

namespace Curio.App.Services;

/// <summary>
/// The frames of one stored preview loop (an animated WebP, <see cref="ThumbKind.Loop"/>), one at a time. It keeps its own
/// copy of the compressed bytes for as long as it lives. The loop is a cache that can be damaged: every failure is an
/// <see cref="InvalidDataException"/>, and nothing larger than a loop can be is decoded.
/// Not thread-safe: one call at a time, and never <see cref="Dispose"/> while one runs.
/// </summary>
public sealed class WebpFrameDecoder : IDisposable
{
    // The maker writes at most 100 frames.
    private const int MaxFrames = 1_000;

    private readonly SKData _data;
    private readonly SKCodec _codec;
    private readonly SKCodecFrameInfo[] _frames;
    private SKBitmap? _heldBy;   // the bitmap that holds frame _held
    private int _held = -1;
    private bool _disposed;

    public WebpFrameDecoder(byte[] webp)
    {
        ArgumentNullException.ThrowIfNull(webp);
        _data = SKData.CreateCopy(webp);
        var codec = SKCodec.Create(_data);
        if (codec is null)
        {
            _data.Dispose();
            throw new InvalidDataException("The preview loop is not a readable picture.");
        }

        var frames = codec.FrameInfo;
        if (codec.EncodedFormat != SKEncodedImageFormat.Webp || frames.Length > MaxFrames
            || codec.Info.Width is < 1 or > ThumbSpec.SmallSide || codec.Info.Height is < 1 or > ThumbSpec.SmallSide)
        {
            codec.Dispose();
            _data.Dispose();
            throw new InvalidDataException("The preview loop is not a WebP of the size of a loop.");
        }

        _codec = codec;
        _frames = frames;
        Width = codec.Info.Width;
        Height = codec.Info.Height;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>1 for a still.</summary>
    public int FrameCount => Math.Max(1, _frames.Length);

    /// <summary>The delay stored for frame <paramref name="i"/>; 0 for a still.</summary>
    public int DelayMs(int i) => _frames.Length == 0 ? 0 : _frames[i].Duration;

    /// <summary>
    /// Draws frame <paramref name="i"/> into <paramref name="target"/> (<see cref="Width"/> x <see cref="Height"/>, BGRA,
    /// premultiplied). A frame that blends onto an earlier one gets that one first: the frame <paramref name="target"/>
    /// still holds from the last call where that will do, else decoded into it again.
    /// </summary>
    public void Decode(int i, SKBitmap target)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentOutOfRangeException.ThrowIfNegative(i);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(i, FrameCount);
        if (target.Width != Width || target.Height != Height || target.ColorType != SKColorType.Bgra8888)
            throw new ArgumentException("The target does not fit the loop.", nameof(target));

        var required = _frames.Length == 0 ? -1 : _frames[i].RequiredFrame;
        var prior = -1;
        if (required >= 0)
        {
            if (!ReferenceEquals(_heldBy, target) || _held < required || _held >= i) Decode(required, target);
            prior = _held;
        }

        _held = -1;   // the target holds no whole frame while it is written
        // A frame that builds on none starts from nothing: the codec leaves what the target held around and under it.
        if (required < 0) target.Erase(SKColors.Transparent);
        var result = _codec.GetPixels(target.Info, target.GetPixels(), new SKCodecOptions { FrameIndex = i, PriorFrame = prior });
        if (result != SKCodecResult.Success) throw new InvalidDataException($"Frame {i} of the preview loop cannot be decoded ({result}).");
        (_heldBy, _held) = (target, i);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _heldBy = null;
        _codec.Dispose();
        _data.Dispose();   // after the codec, which reads it
    }
}
