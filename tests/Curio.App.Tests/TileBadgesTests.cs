using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.Core.Import;
using Curio.Data.Queries;

namespace Curio.App.Tests;

public class TileBadgesTests
{
    private static TileInfo Info(string mime, string ext, long? duration = null, int? frames = 1, DecodeState state = DecodeState.Ok) =>
        new(1, mime, ext, 10, 10, duration, frames, state, "inbox");

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(59_000, "0:59")]
    [InlineData(61_000, "1:01")]
    [InlineData(3_599_999, "59:59")]
    [InlineData(3_600_000, "1:00:00")]
    [InlineData(36_061_000, "10:01:01")]
    public void Videos_show_their_duration(long ms, string badge) => Assert.Equal(badge, TileBadges.For(Info("video/mp4", "mp4", ms, 100)));

    [Fact]
    public void A_video_without_a_duration_has_no_badge() => Assert.Null(TileBadges.For(Info("video/mp4", "mp4")));

    [Fact]
    public void Animations()
    {
        Assert.Equal("GIF", TileBadges.For(Info("image/gif", "gif", 500, 5)));
        Assert.Equal(Strings.GridBadgeAnimated, TileBadges.For(Info("image/webp", "webp", 500, 5)));
        Assert.Null(TileBadges.For(Info("image/gif", "gif", frames: 1)));
    }

    [Fact]
    public void Unsupported_files_show_the_extension() =>
        Assert.Equal("HEIC", TileBadges.For(Info("image/heic", "heic", state: DecodeState.Unsupported)));

    [Fact]
    public void Quarantined_files_show_a_glyph_not_text() =>
        Assert.Null(TileBadges.For(Info("video/mp4", "mp4", 1_000, state: DecodeState.Quarantined)));

    [Fact]
    public void A_plain_image_has_none() => Assert.Null(TileBadges.For(Info("image/png", "png")));

    [Theory]
    [InlineData("image/png", 1, DecodeState.Ok, TilePlaceholder.Image)]
    [InlineData("image/gif", 3, DecodeState.Ok, TilePlaceholder.Animation)]
    [InlineData("video/webm", null, DecodeState.Ok, TilePlaceholder.Video)]
    [InlineData("image/svg+xml", null, DecodeState.Ok, TilePlaceholder.Vector)]
    [InlineData("application/pdf", null, DecodeState.Ok, TilePlaceholder.Other)]
    [InlineData("image/bmp", null, DecodeState.Unsupported, TilePlaceholder.Unsupported)]
    [InlineData("image/png", null, DecodeState.Quarantined, TilePlaceholder.Quarantined)]
    public void Placeholder_kind(string mime, int? frames, DecodeState state, TilePlaceholder expected) =>
        Assert.Equal(expected, TileBadges.PlaceholderFor(Info(mime, "x", frames: frames, state: state)));
}
