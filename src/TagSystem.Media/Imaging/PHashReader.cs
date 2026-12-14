using NetVips;

namespace TagSystem.Media.Imaging;

public static class PHashReader
{
    /// <summary>
    /// Shrink-on-load 32x32 grey thumbnail (auto-rotated, first frame, alpha flattened onto white) fed to
    /// <see cref="PHash.Compute"/>. Null when the file's samples are not 8 or 16-bit unsigned (float, signed, complex),
    /// as for <see cref="PixelHashReader"/>. Corrupt or truncated files throw <see cref="VipsException"/> (fail-on error).
    /// <para>Memory: shrinking on load does not bound every decoder. Without shrink-on-load (PNG, GIF, TIFF) the thumbnail
    /// pipeline holds about a thousand rows of the full width; most decoders hold a whole frame, and a progressive JPEG
    /// every coefficient of the full-size image. <see cref="MediaAnalyzer"/> decides when this may run and takes the
    /// <see cref="DecodeMemoryGate"/> for it (<see cref="MediaAnalyzer.DecodePeakBytes"/>).</para>
    /// </summary>
    public static PHashResult? Compute(string path)
    {
        VipsSetup.EnsureInitialized();
        // The thumbnailer converts float and signed sources to 8-bit sRGB, so look at the file's own sample format first.
        using (var source = Image.NewFromFile(path, failOn: Enums.FailOn.Error))
        {
            if (source.Format is not (Enums.BandFormat.Uchar or Enums.BandFormat.Ushort)) return null;
        }

        using var thumb = Image.Thumbnail(path, 32, height: 32, size: Enums.Size.Force, failOn: Enums.FailOn.Error);
        return FromThumb32(thumb);
    }

    /// <summary>
    /// The pHash of an image already loaded (a video frame, decoded from ffmpeg's PNG): forced to 32x32, then the same
    /// flatten and grey steps as <see cref="Compute"/>. Null for samples that are not 8 or 16-bit unsigned. Decoding happens
    /// here, so the caller holds the decode gate and the marker.
    /// </summary>
    public static PHashResult? FromImage(Image image)
    {
        if (image.Format is not (Enums.BandFormat.Uchar or Enums.BandFormat.Ushort)) return null;
        using var thumb = image.ThumbnailImage(32, height: 32, size: Enums.Size.Force, failOn: Enums.FailOn.Error);
        return FromThumb32(thumb);
    }

    /// <summary>Alpha flattened onto white, grey, 8-bit, fed to <see cref="PHash.Compute"/>.</summary>
    private static PHashResult? FromThumb32(Image thumb)
    {
        if (thumb.Format is not (Enums.BandFormat.Uchar or Enums.BandFormat.Ushort)) return null;
        var wide = thumb.Format == Enums.BandFormat.Ushort;
        var white = wide ? 65535.0 : 255.0;
        using var flat = thumb.HasAlpha() ? thumb.Flatten(background: [white], maxAlpha: white) : thumb.Copy();
        using var grey = flat.Colourspace(Enums.Interpretation.Bw);
        using var bytes = grey.Format == Enums.BandFormat.Ushort ? grey.Linear([255.0 / 65535], [0.5]) : grey.Copy();
        using var cast = bytes.Cast(Enums.BandFormat.Uchar);
        using var band = cast.ExtractBand(0);
        return PHash.Compute(band.WriteToMemory<byte>());
    }
}
