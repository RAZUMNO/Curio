using System.Runtime.InteropServices;
using Curio.App.Services;
using SkiaSharp;

namespace Curio.App.Tests;

public class WebpFrameDecoderTests
{
    private static SKBitmap Target(WebpFrameDecoder decoder) =>
        new(new SKImageInfo(decoder.Width, decoder.Height, SKColorType.Bgra8888, SKAlphaType.Premul));

    private static byte[] Pixels(SKBitmap bitmap)
    {
        var bytes = new byte[bitmap.ByteCount];
        Marshal.Copy(bitmap.GetPixels(), bytes, 0, bytes.Length);
        return bytes;
    }

    // What libvips reads of each frame, as BGRA.
    private static byte[][] Expected(byte[] webp, int frames, int width, int height)
    {
        using var all = NetVips.Image.NewFromBuffer(webp, kwargs: new NetVips.VOption { { "n", -1 } });
        var result = new byte[frames][];
        for (var i = 0; i < frames; i++)
        {
            using var page = all.ExtractArea(0, i * height, width, height);
            var raw = page.WriteToMemory<byte>();
            var bands = page.Bands;
            var bgra = new byte[width * height * 4];
            for (var p = 0; p < width * height; p++)
            {
                (bgra[p * 4], bgra[(p * 4) + 1], bgra[(p * 4) + 2], bgra[(p * 4) + 3]) =
                    (raw[(p * bands) + 2], raw[(p * bands) + 1], raw[p * bands], 255);
            }

            result[i] = bgra;
        }

        return result;
    }

    [Fact]
    public void Reads_frame_count_and_delays()
    {
        using var decoder = new WebpFrameDecoder(Loops.Webp(64, 48, 100, 300, 200));

        Assert.Equal(3, decoder.FrameCount);
        Assert.Equal([100, 300, 200], Enumerable.Range(0, 3).Select(decoder.DelayMs));
        Assert.Equal((64, 48), (decoder.Width, decoder.Height));
    }

    [Fact]
    public void A_still_has_one_frame()
    {
        using var decoder = new WebpFrameDecoder(Loops.Webp(64, 48, 100));

        Assert.Equal(1, decoder.FrameCount);
    }

    [Theory]
    [InlineData("0,1,2,3,4,5")]
    [InlineData("5,2,4,0,3,1")]   // whatever was in the target before, a frame comes out whole
    public void Decodes_each_frame(string order)
    {
        var webp = Loops.Webp(64, 48, 100, 100, 100, 100, 100, 100);
        var expected = Expected(webp, 6, 64, 48);
        using var decoder = new WebpFrameDecoder(webp);
        using var target = Target(decoder);

        foreach (var i in order.Split(',').Select(int.Parse))
        {
            decoder.Decode(i, target);
            Assert.True(expected[i].AsSpan().SequenceEqual(Pixels(target)), $"frame {i} differs");
        }
    }

    [Fact]
    public void Damaged_and_foreign_bytes_are_refused()
    {
        Assert.Throws<InvalidDataException>(() => new WebpFrameDecoder([1, 2, 3, 4]));
        using var png = NetVips.Image.Black(8, 8);
        Assert.Throws<InvalidDataException>(() => new WebpFrameDecoder(png.PngsaveBuffer()));
    }

    [Fact]
    public void A_frame_larger_than_a_loop_can_be_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => new WebpFrameDecoder(Loops.Webp(400, 64, 100, 100)));
    }

    [Fact]
    public void A_disposed_decoder_decodes_nothing()
    {
        var decoder = new WebpFrameDecoder(Loops.Webp(64, 48, 100, 100));
        using var target = Target(decoder);
        decoder.Dispose();
        decoder.Dispose();

        Assert.Throws<ObjectDisposedException>(() => decoder.Decode(0, target));
    }
}
