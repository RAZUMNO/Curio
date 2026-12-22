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

    /// <summary>The name a screen reader says for a tile: what it is, and its badge ("Video, 1:23").</summary>
    public static string Name(TileInfo? info, string? badge)
    {
        var kind = info is null ? Strings.GridNameOther : PlaceholderFor(info) switch
        {
            TilePlaceholder.Image => Strings.GridNameImage,
            TilePlaceholder.Video => Strings.GridNameVideo,
            TilePlaceholder.Animation => Strings.GridNameAnimation,
            TilePlaceholder.Vector => Strings.GridNameVector,
            TilePlaceholder.Unsupported => Strings.GridNameUnsupported,
            TilePlaceholder.Quarantined => Strings.GridNameQuarantined,
            _ => Strings.GridNameOther,
        };
        return badge is null ? kind : string.Format(CultureInfo.CurrentCulture, Strings.GridNameWithBadge, kind, badge);
    }

    public static TilePlaceholder PlaceholderFor(TileInfo t)
    {
        ArgumentNullException.ThrowIfNull(t);
        return t.State switch
        {
            DecodeState.Quarantined => TilePlaceholder.Quarantined,
            DecodeState.Unsupported => TilePlaceholder.Unsupported,
            _ => KindOf(t.Mime, t.FrameCount),
        };
    }

    /// <summary>What kind of file it is, whether or not it can be decoded.</summary>
    internal static TilePlaceholder KindOf(string mime, int? frameCount) => mime switch
    {
        _ when mime.StartsWith("video/", StringComparison.Ordinal) => TilePlaceholder.Video,
        "image/svg+xml" => TilePlaceholder.Vector,
        _ when mime.StartsWith("image/", StringComparison.Ordinal) => frameCount > 1 ? TilePlaceholder.Animation : TilePlaceholder.Image,
        _ => TilePlaceholder.Other,
    };

    // m:ss, and h:mm:ss from one hour; whole seconds, rounded down.
    internal static string Duration(long ms)
    {
        var total = Math.Max(0, ms) / 1000;
        var (hours, minutes, seconds) = (total / 3600, total / 60 % 60, total % 60);
        return hours > 0
            ? string.Format(CultureInfo.CurrentCulture, Strings.GridBadgeDurationHours, hours, minutes, seconds)
            : string.Format(CultureInfo.CurrentCulture, Strings.GridBadgeDuration, minutes, seconds);
    }
}
