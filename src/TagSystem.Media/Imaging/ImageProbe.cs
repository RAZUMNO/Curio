using NetVips;

namespace TagSystem.Media.Imaging;

/// <summary>Header facts about an image; <see cref="DelaysMs"/> is empty unless <see cref="Frames"/> &gt; 1.</summary>
public sealed record ImageHeader(int Width, int Height, int Frames, int[] DelaysMs, int Orientation, string Loader, int BitDepth, bool IsAnimated);

public static class ImageProbe
{
    /// <summary>
    /// Reads dimensions and metadata without touching pixels. Throws <see cref="VipsException"/> when libvips
    /// cannot open the file and <see cref="InvalidDataException"/> when the header is inconsistent.
    /// </summary>
    public static ImageHeader Read(string path)
    {
        VipsSetup.EnsureInitialized();
        using var img = Image.NewFromFile(path, access: Enums.Access.Sequential, failOn: Enums.FailOn.None);
        var frames = Math.Max(1, img.Contains("n-pages") ? (int)img.Get("n-pages") : 1);
        var delays = frames > 1 && img.Contains("delay") ? (int[])img.Get("delay") : [];
        if (frames > 1 && delays.Length != frames)
        {
            throw new InvalidDataException($"Animation has {frames} frames but {delays.Length} delays.");
        }

        var orientation = img.Contains("orientation") ? (int)img.Get("orientation") : 1;
        var loader = img.Contains("vips-loader") ? (string)img.Get("vips-loader") : "unknown";
        var depth = img.Format is Enums.BandFormat.Ushort or Enums.BandFormat.Short ? 16 : 8;
        // Animated loaders report the page height as the frame height; the single-frame height is the image height.
        var height = frames > 1 && img.Contains("page-height") ? (int)img.Get("page-height") : img.Height;
        return new ImageHeader(img.Width, height, frames, delays, orientation, loader, depth, frames > 1);
    }
}
