using NetVips;

namespace TagSystem.Media.Imaging;

public static class PHashReader
{
    /// <summary>Shrink-on-load 32x32 grey thumbnail (auto-rotated, first frame, alpha flattened onto white).</summary>
    public static PHashResult Compute(string path)
    {
        VipsSetup.EnsureInitialized();
        using var thumb = Image.Thumbnail(path, 32, height: 32, size: Enums.Size.Force);
        using var flat = thumb.HasAlpha() ? thumb.Flatten(background: [255.0]) : thumb.Copy();
        using var grey = flat.Colourspace(Enums.Interpretation.Bw);
        using var cast = grey.Cast(Enums.BandFormat.Uchar);
        using var band = cast.ExtractBand(0);
        return PHash.Compute(band.WriteToMemory<byte>());
    }
}
