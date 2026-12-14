using NetVips;
using TagSystem.Core.Thumbs;

namespace TagSystem.Media.Imaging;

/// <summary>
/// Encodes a rendered thumbnail (spec §7.1): 8-bit sRGB, alpha kept, WebP at <see cref="ThumbSpec.WebpQuality"/>, no
/// metadata. An embedded ICC profile (Display P3, Adobe RGB, a CMYK profile) is converted to sRGB with it; without one,
/// other colour spaces (CMYK, Lab, 16-bit RGB or grey) go through libvips' own conversion. The image is not rotated
/// here: the reader applies the orientation. Evaluates <paramref name="image"/>'s pipeline, so a caller that hands
/// in a lazy decode holds the decode gate and the marker.
/// </summary>
public static class ThumbnailEncoder
{
    public static EncodedThumb Encode(Image image)
    {
        VipsSetup.EnsureInitialized();
        var steps = new List<Image>();
        try
        {
            var img = image;
            Image Step(Image next)
            {
                steps.Add(next);
                return next;
            }

            if (img.Coding != Enums.Coding.None)
            {
                img = Step(img.Colourspace(Enums.Interpretation.Srgb));
            }

            if (img.Contains("icc-profile-data"))
            {
                // To 8-bit sRGB through the embedded profile; extra bands (alpha) pass through, scaled to 8 bits.
                img = Step(img.IccTransform("srgb", embedded: true, intent: Enums.Intent.Perceptual, depth: 8));
            }
            else if (img.Interpretation is not (Enums.Interpretation.Srgb or Enums.Interpretation.Bw))
            {
                img = Step(img.Colourspace(Enums.Interpretation.Srgb));
            }

            if (img.Format == Enums.BandFormat.Ushort)
            {
                img = Step(Step(img.Linear([255.0 / 65535], [0.5])).Cast(Enums.BandFormat.Uchar));
            }
            else if (img.Format != Enums.BandFormat.Uchar)
            {
                img = Step(img.Cast(Enums.BandFormat.Uchar));
            }

            if (img.Bands <= 2)
            {
                // Grey (with or without alpha) is stored as sRGB like everything else.
                img = Step(Step(img.Copy(interpretation: Enums.Interpretation.Bw)).Colourspace(Enums.Interpretation.Srgb));
            }

            var bands = img.HasAlpha() ? 4 : 3;
            if (img.Bands > bands)
            {
                img = Step(img.ExtractBand(0, n: bands));
            }

            var data = img.WebpsaveBuffer(q: ThumbSpec.WebpQuality, keep: Enums.ForeignKeep.None);
            return new EncodedThumb(data, img.Width, img.Height);
        }
        finally
        {
            foreach (var step in steps)
            {
                step.Dispose();
            }
        }
    }
}
