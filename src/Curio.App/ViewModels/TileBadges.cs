using System.Globalization;
using Curio.App.Resources;
using Curio.Core.Import;
using Curio.Data.Queries;

namespace Curio.App.ViewModels;

/// <summary>What a tile draws instead of a thumbnail it does not have.</summary>
public enum TilePlaceholder { None, Image, Video, Animation, Vector, Other, Unsupported, Quarantined }

/// <summary>The text badge of a tile and the kind of its placeholder (spec §10).</summary>
public static class TileBadges
{
    /// <summary>
    /// The badge text, or null. A quarantined file has none: its tile draws a warning glyph from the icon geometry
    /// (<see cref="TilePlaceholder.Quarantined"/>).
    /// </summary>
    public static string? For(TileInfo t)
    {
        ArgumentNullException.ThrowIfNull(t);
        return PlaceholderFor(t) switch
        {
            TilePlaceholder.Unsupported => t.Ext.ToUpperInvariant(),
            TilePlaceholder.Video => t.DurationMs is { } ms ? Duration(ms) : null,
            TilePlaceholder.Animation => t.Mime == "image/gif" ? Strings.GridBadgeGif : Strings.GridBadgeAnimated,
            _ => null,
        };
    }

    public static TilePlaceholder PlaceholderFor(TileInfo t)
    {
        ArgumentNullException.ThrowIfNull(t);
        return t.State switch
        {
            DecodeState.Quarantined => TilePlaceholder.Quarantined,
            DecodeState.Unsupported => TilePlaceholder.Unsupported,
            _ when t.Mime.StartsWith("video/", StringComparison.Ordinal) => TilePlaceholder.Video,
            _ when t.Mime == "image/svg+xml" => TilePlaceholder.Vector,
            _ when t.Mime.StartsWith("image/", StringComparison.Ordinal) => t.FrameCount > 1 ? TilePlaceholder.Animation : TilePlaceholder.Image,
            _ => TilePlaceholder.Other,
        };
    }

    // m:ss, and h:mm:ss from one hour; whole seconds, rounded down.
    private static string Duration(long ms)
    {
        var total = Math.Max(0, ms) / 1000;
        var (hours, minutes, seconds) = (total / 3600, total / 60 % 60, total % 60);
        return hours > 0
            ? string.Format(CultureInfo.CurrentCulture, Strings.GridBadgeDurationHours, hours, minutes, seconds)
            : string.Format(CultureInfo.CurrentCulture, Strings.GridBadgeDuration, minutes, seconds);
    }
}
