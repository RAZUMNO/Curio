using System.Buffers.Binary;
using System.Security.Cryptography;
using TagSystem.Core.Hashing;

namespace TagSystem.Media.Imaging;

/// <summary>
/// Streaming "as displayed" pixel hash (spec §6.1, ST-M1-5, ST-M1-7). The result is persistent
/// data in user libraries: from the first release on, the byte layout below is frozen and may change only
/// together with a new tag.
/// <code>
/// SHA-256 over:
///   "TSPH1"                          5 ASCII bytes
///   int32 LE  width, height, frames
///   int32 LE  one delay (ms) per frame when frames &gt; 1; none when frames == 1
///   int32 LE  bit depth (8 or 16)
///   int32 LE  colour-band count (3 = RGB, 4 = CMYK)
///   int32 LE  alpha flag of the hashed stream (0 = no alpha band, 1 = alpha band kept)
///   pixel samples of every frame, row-major, interleaved, 16-bit samples little-endian
///   32 bytes  ICC digest: zeros when there is no profile or it is standard sRGB,
///             otherwise SHA-256(profile bytes)
/// </code>
/// The header is self-delimiting because the constructor accepts one canonical form only:
/// <c>delaysMs.Count == frames</c> when <c>frames &gt; 1</c>, empty when <c>frames == 1</c> (a still
/// carries no delay, so a one-frame GIF and the same PNG hash alike), and 3 colour bands (RGB; spec §6.1
/// converts grey and palette to RGB first) or 4 (CMYK, which stays CMYK). Anything else throws.
/// Colour bands and the alpha flag are separate fields, so CMYK and RGB with a kept alpha band never collide.
/// Two streams run in parallel: one with the alpha band, one without. A fully opaque alpha band
/// (255, or 65535 for 16-bit) is dropped (spec §6.1), so <see cref="Finish"/> returns the
/// no-alpha stream in that case, and no second decode is needed.
/// </summary>
public sealed class PixelHasher : IDisposable
{
    private readonly IncrementalHash _withAlpha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly IncrementalHash _noAlpha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly int _bytesPerSample, _colourBytes, _pixelBytes;
    private readonly bool _hasAlpha;
    private readonly long _expectedBytes;
    private readonly byte[] _scratch = new byte[1 << 16];
    private readonly byte[] _carry;
    private int _carryLen;
    private long _received;
    private bool _alphaOpaque = true;
    private bool _finished;

    public PixelHasher(int width, int height, int frames, IReadOnlyList<int> delaysMs, int bitDepth, int colourBands, bool hasAlpha)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frames);
        if (colourBands is not (3 or 4))
            throw new ArgumentOutOfRangeException(nameof(colourBands), "Colour bands must be 3 (RGB, spec 6.1 normalizes grey and palette to RGB) or 4 (CMYK, kept as is).");
        if (bitDepth is not (8 or 16)) throw new ArgumentOutOfRangeException(nameof(bitDepth), "Bit depth must be 8 or 16.");
        if (delaysMs.Count != (frames > 1 ? frames : 0))
            throw new ArgumentException("Animations (frames > 1) need exactly one delay per frame; stills carry none.", nameof(delaysMs));

        _bytesPerSample = bitDepth / 8;
        _colourBytes = colourBands * _bytesPerSample;
        _pixelBytes = _colourBytes + (hasAlpha ? _bytesPerSample : 0);
        _hasAlpha = hasAlpha;
        _carry = new byte[_pixelBytes];
        _expectedBytes = checked((long)width * height * frames * _pixelBytes);
        Header(_withAlpha, width, height, frames, delaysMs, bitDepth, colourBands, alpha: true);
        Header(_noAlpha, width, height, frames, delaysMs, bitDepth, colourBands, alpha: false);
    }

    private static void Header(IncrementalHash h, int w, int ht, int frames, IReadOnlyList<int> delays, int depth, int colourBands, bool alpha)
    {
        h.AppendData("TSPH1"u8);
        I(h, w); I(h, ht); I(h, frames);
        foreach (var d in delays) I(h, d);
        I(h, depth); I(h, colourBands); I(h, alpha ? 1 : 0);
    }

    private static void I(IncrementalHash h, int v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(b, v);
        h.AppendData(b);
    }

    /// <summary>Appends interleaved samples; chunks may split pixels and samples anywhere.</summary>
    public void AppendRows(ReadOnlySpan<byte> rows)
    {
        if (_finished) throw new InvalidOperationException("Hash already finished.");
        if (rows.Length > _expectedBytes - _received)
            throw new InvalidOperationException("More pixel data than width x height x frames.");
        _received += rows.Length;

        if (_carryLen > 0)
        {
            var take = Math.Min(_pixelBytes - _carryLen, rows.Length);
            rows[..take].CopyTo(_carry.AsSpan(_carryLen));
            _carryLen += take;
            rows = rows[take..];
            if (_carryLen < _pixelBytes) return;
            Process(_carry);
            _carryLen = 0;
        }

        var whole = rows.Length - rows.Length % _pixelBytes;
        if (whole > 0) Process(rows[..whole]);
        var tail = rows[whole..];
        tail.CopyTo(_carry);
        _carryLen = tail.Length;
    }

    /// <summary>Consumes whole pixels only.</summary>
    private void Process(ReadOnlySpan<byte> pixels)
    {
        if (!_hasAlpha)
        {
            _noAlpha.AppendData(pixels);
            return;
        }

        _withAlpha.AppendData(pixels);
        if (!_alphaOpaque) return; // the no-alpha stream can no longer be chosen

        var o = 0;
        for (var i = 0; i < pixels.Length; i += _pixelBytes)
        {
            var alpha = pixels.Slice(i + _colourBytes, _bytesPerSample);
            if (_bytesPerSample == 1 ? alpha[0] != 255 : BinaryPrimitives.ReadUInt16LittleEndian(alpha) != 65535)
            {
                _alphaOpaque = false;
                return;
            }

            pixels.Slice(i, _colourBytes).CopyTo(_scratch.AsSpan(o));
            o += _colourBytes;
            if (o + _colourBytes > _scratch.Length)
            {
                _noAlpha.AppendData(_scratch, 0, o);
                o = 0;
            }
        }

        if (o > 0) _noAlpha.AppendData(_scratch, 0, o);
    }

    public Hash256 Finish(ReadOnlySpan<byte> iccProfileOrEmpty)
    {
        if (_finished) throw new InvalidOperationException("Hash already finished.");
        if (_received != _expectedBytes)
            throw new InvalidOperationException("Fewer pixel bytes than width x height x frames.");
        _finished = true;

        var chosen = _hasAlpha && !_alphaOpaque ? _withAlpha : _noAlpha;
        Span<byte> digest = stackalloc byte[32];
        if (!iccProfileOrEmpty.IsEmpty && !SrgbProfile.IsStandardSrgb(iccProfileOrEmpty)) SHA256.HashData(iccProfileOrEmpty, digest);
        else digest.Clear();
        chosen.AppendData(digest);
        return Hash256.FromBytes(chosen.GetHashAndReset());
    }

    public void Dispose()
    {
        _withAlpha.Dispose();
        _noAlpha.Dispose();
    }
}
