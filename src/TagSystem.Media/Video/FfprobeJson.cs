using System.Text.Json.Serialization;

namespace TagSystem.Media.Video;

// The parts of ffprobe's JSON that VideoProbe (`-show_format -show_streams`) and FfmpegImageDecoder (`-show_streams
// -show_stream_groups -show_frames`) read. ffprobe writes most numbers as strings ("duration": "1.000000", "nb_frames":
// "10"), the sizes, indexes, crops, disposition flags and the rotation as numbers.

public sealed record FfprobeOutput(
    [property: JsonPropertyName("streams")] List<FfprobeStream>? Streams,
    [property: JsonPropertyName("format")] FfprobeFormat? Format,
    [property: JsonPropertyName("frames")] List<FfprobeFrame>? Frames = null,
    [property: JsonPropertyName("stream_groups")] List<FfprobeStreamGroup>? StreamGroups = null);

public sealed record FfprobeStream(
    [property: JsonPropertyName("codec_type")] string? CodecType,
    [property: JsonPropertyName("codec_name")] string? CodecName,
    [property: JsonPropertyName("width")] int? Width,
    [property: JsonPropertyName("height")] int? Height,
    [property: JsonPropertyName("nb_frames")] string? NbFrames,
    [property: JsonPropertyName("duration")] string? Duration,
    [property: JsonPropertyName("tags")] Dictionary<string, string>? Tags,
    [property: JsonPropertyName("side_data_list")] List<FfprobeSideData>? SideDataList,
    [property: JsonPropertyName("disposition")] FfprobeDisposition? Disposition,
    [property: JsonPropertyName("index")] int? Index = null);

/// <summary>
/// A stream's, frame's or stream group's side data. <see cref="Rotation"/> is set for the "Display Matrix" entry (degrees,
/// counter-clockwise); the crops for the "Frame Cropping" entry (the container's crop, e.g. a HEIF <c>clap</c>, which
/// ffmpeg applies before the rotation).
/// </summary>
public sealed record FfprobeSideData(
    [property: JsonPropertyName("side_data_type")] string? SideDataType,
    [property: JsonPropertyName("rotation")] double? Rotation,
    [property: JsonPropertyName("crop_top")] int? CropTop = null,
    [property: JsonPropertyName("crop_bottom")] int? CropBottom = null,
    [property: JsonPropertyName("crop_left")] int? CropLeft = null,
    [property: JsonPropertyName("crop_right")] int? CropRight = null);

/// <summary>
/// <see cref="AttachedPic"/> is 1 for cover art: a picture stored beside audio, not a video. <see cref="Default"/> is 1 for
/// a HEIF file's primary item (a stream or a tile grid).
/// </summary>
public sealed record FfprobeDisposition(
    [property: JsonPropertyName("attached_pic")] int? AttachedPic,
    [property: JsonPropertyName("default")] int? Default = null);

public sealed record FfprobeFormat([property: JsonPropertyName("duration")] string? Duration);

/// <summary>One decoded frame (<c>-show_frames</c>): its size as the decoder outputs it.</summary>
public sealed record FfprobeFrame(
    [property: JsonPropertyName("media_type")] string? MediaType,
    [property: JsonPropertyName("stream_index")] int? StreamIndex,
    [property: JsonPropertyName("width")] int? Width,
    [property: JsonPropertyName("height")] int? Height,
    [property: JsonPropertyName("side_data_list")] List<FfprobeSideData>? SideDataList);

/// <summary>A stream group (<c>-show_stream_groups</c>); a HEIF tile grid is <c>"type": "Tile Grid"</c>.</summary>
public sealed record FfprobeStreamGroup(
    [property: JsonPropertyName("index")] int? Index,
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("components")] List<FfprobeGroupComponent>? Components,
    [property: JsonPropertyName("disposition")] FfprobeDisposition? Disposition,
    [property: JsonPropertyName("side_data_list")] List<FfprobeSideData>? SideDataList);

/// <summary>A tile grid's parameters: the composed (and cropped) output size and its tiles' streams.</summary>
public sealed record FfprobeGroupComponent(
    [property: JsonPropertyName("nb_tiles")] int? NbTiles,
    [property: JsonPropertyName("width")] int? Width,
    [property: JsonPropertyName("height")] int? Height,
    [property: JsonPropertyName("subcomponents")] List<FfprobeTile>? Subcomponents);

public sealed record FfprobeTile([property: JsonPropertyName("stream_index")] int? StreamIndex);

[JsonSerializable(typeof(FfprobeOutput))]
public sealed partial class FfprobeJsonContext : JsonSerializerContext;
