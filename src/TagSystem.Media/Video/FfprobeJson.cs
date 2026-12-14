using System.Text.Json.Serialization;

namespace TagSystem.Media.Video;

// The parts of `ffprobe -of json -show_format -show_streams` that VideoProbe reads. ffprobe writes most numbers as
// strings ("duration": "1.000000", "nb_frames": "10"), the sizes, the disposition flags and the rotation as numbers.

public sealed record FfprobeOutput(
    [property: JsonPropertyName("streams")] List<FfprobeStream>? Streams,
    [property: JsonPropertyName("format")] FfprobeFormat? Format);

public sealed record FfprobeStream(
    [property: JsonPropertyName("codec_type")] string? CodecType,
    [property: JsonPropertyName("codec_name")] string? CodecName,
    [property: JsonPropertyName("width")] int? Width,
    [property: JsonPropertyName("height")] int? Height,
    [property: JsonPropertyName("nb_frames")] string? NbFrames,
    [property: JsonPropertyName("duration")] string? Duration,
    [property: JsonPropertyName("tags")] Dictionary<string, string>? Tags,
    [property: JsonPropertyName("side_data_list")] List<FfprobeSideData>? SideDataList,
    [property: JsonPropertyName("disposition")] FfprobeDisposition? Disposition);

/// <summary>A stream's side data; <see cref="Rotation"/> is set for the "Display Matrix" entry (degrees, counter-clockwise).</summary>
public sealed record FfprobeSideData(
    [property: JsonPropertyName("side_data_type")] string? SideDataType,
    [property: JsonPropertyName("rotation")] double? Rotation);

/// <summary><see cref="AttachedPic"/> is 1 for cover art: a picture stored beside audio, not a video.</summary>
public sealed record FfprobeDisposition([property: JsonPropertyName("attached_pic")] int? AttachedPic);

public sealed record FfprobeFormat([property: JsonPropertyName("duration")] string? Duration);

[JsonSerializable(typeof(FfprobeOutput))]
public sealed partial class FfprobeJsonContext : JsonSerializerContext;
