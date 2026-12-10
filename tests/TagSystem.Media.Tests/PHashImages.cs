using NetVips;
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

/// <summary>Synthetic images for the pHash tests (libvips only, no binary fixtures).</summary>
internal static class PHashImages
{
    static PHashImages() => VipsSetup.EnsureInitialized();

    /// <summary>Zero mean, the given standard deviation (float).</summary>
    private static Image Normalised(Image img, double std)
    {
        var scale = std / img.Deviate();
        return img.Linear([scale], [-img.Avg() * scale]);
    }

    /// <summary>
    /// 1/f-like greyscale "photo": blurred noise at sigma 2, 6, 18 and 50, amplitude rising with sigma, no shared gradient,
    /// normalised to mean 128 and standard deviation 40.
    /// </summary>
    public static Image Photo(int w, int h, int seed)
    {
        Image? sum = null;
        double[] sigmas = [2, 6, 18, 50];
        for (var i = 0; i < sigmas.Length; i++)
        {
            using var noise = Image.Gaussnoise(w, h, sigma: 50, mean: 128, seed: seed * 10 + i);
            using var blurred = noise.Gaussblur(sigmas[i]);
            using var octave = Normalised(blurred, 1 + i);   // amplitude 1, 2, 3, 4
            var next = sum is null ? octave.Copy() : sum.Add(octave);
            sum?.Dispose();
            sum = next;
        }

        using var total = sum!;
        using var scaled = Normalised(total, 40);
        using var shifted = scaled.Linear([1.0], [128.0]);
        return shifted.Cast(Enums.BandFormat.Uchar).Copy(interpretation: Enums.Interpretation.Bw);
    }

    public static Image Flat(int w, int h, double level) =>
        Image.Black(w, h).Linear([1.0], [level]).Cast(Enums.BandFormat.Uchar).Copy(interpretation: Enums.Interpretation.Bw);

    /// <summary>Flat level plus blurred noise of the given standard deviation.</summary>
    public static Image Noisy(int w, int h, double level, double std, double blur, int seed)
    {
        using var noise = Image.Gaussnoise(w, h, sigma: 50, mean: 128, seed: seed);
        using var b = blur > 0 ? noise.Gaussblur(blur) : noise.Copy();
        using var n = Normalised(b, std);
        using var shifted = n.Linear([1.0], [level]);
        return shifted.Cast(Enums.BandFormat.Uchar).Copy(interpretation: Enums.Interpretation.Bw);
    }

    /// <summary>White page with a black grid of 8 px lines every 64 px.</summary>
    public static Image LineArt(int size)
    {
        using var xyz = Image.Xyz(size, size);
        using var x = xyz.ExtractBand(0).RemainderConst([64.0]).RelationalConst(Enums.OperationRelational.Less, [8.0]);
        using var y = xyz.ExtractBand(1).RemainderConst([64.0]).RelationalConst(Enums.OperationRelational.Less, [8.0]);
        using var lines = x.Boolean(y, Enums.OperationBoolean.Or);
        return lines.Invert().Cast(Enums.BandFormat.Uchar).Copy(interpretation: Enums.Interpretation.Bw);
    }

    /// <summary>A left-to-right ramp of <paramref name="levels"/> grey levels above <paramref name="low"/>.</summary>
    public static Image Ramp(int w, int h, int low, double levels)
    {
        using var x = Image.Xyz(w, h).ExtractBand(0);
        using var r = x.Linear([levels / w], [low]).Floor();
        return r.Cast(Enums.BandFormat.Uchar).Copy(interpretation: Enums.Interpretation.Bw);
    }
}
