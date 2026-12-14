using NetVips;
using TagSystem.Core.Thumbs;

namespace TagSystem.Media.Imaging;

public static class PHashReader
{
    /// <summary>
    /// The pHash of the file as the analysis takes it (<see cref="MediaAnalyzer"/>): the shrink-on-load read of
    /// <see cref="ThumbnailMaker.ShrinkRead"/> at <see cref="ThumbSpec.SmallSide"/> (auto-rotated, first frame), then
    /// <see cref="FromThumbnail"/>. Null when the file's samples are not 8 or 16-bit unsigned (float, signed, complex), as
    /// for <see cref="PixelHashReader"/>. Corrupt or truncated files throw <see cref="VipsException"/> (fail-on error).
    /// <para>Memory: shrinking on load does not bound every decoder. Without shrink-on-load (PNG, GIF, TIFF) the thumbnail
    /// pipeline holds about a thousand rows of the full width; most decoders hold a whole frame, and a progressive JPEG
    /// every coefficient of the full-size image. <see cref="MediaAnalyzer"/> decides when this may run and takes the
    /// <see cref="DecodeMemoryGate"/> for it (<see cref="MediaAnalyzer.DecodePeakBytes"/>).</para>
    /// </summary>
    public static PHashResult? Compute(string path)
    {
        using var thumb = ThumbnailMaker.ShrinkRead(path, ThumbSpec.SmallSide);
        return thumb is null ? null : FromThumbnail(thumb);
    }

    /// <summary>
    /// The pHash of a small rendition already in memory (the analysis' <see cref="ThumbSpec.SmallSide"/> read of an image
    /// or a video frame): alpha flattened onto white, forced to 32x32, grey, 8-bit, fed to <see cref="PHash.Compute"/>.
    /// Null for samples that are not 8 or 16-bit unsigned.
    /// </summary>
    public static PHashResult? FromThumbnail(Image thumb)
    {
        if (thumb.Format is not (Enums.BandFormat.Uchar or Enums.BandFormat.Ushort)) return null;
        using var thumb32 = thumb.ThumbnailImage(32, height: 32, size: Enums.Size.Force, failOn: Enums.FailOn.Error);
        return FromThumb32(thumb32);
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
