using System.Text.Json;
using System.Text.Json.Serialization;

namespace Curio.App.Services;

/// <summary>How animated files play in the grid (spec §15); stored by name.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PlayInGrid>))]
public enum PlayInGrid { Off, GifsOnly, GifsAndVideos }

/// <summary>
/// The settings of the app itself, kept per user outside any library (<see cref="AppSettingsStore"/>): the library to
/// open at start, and the choices that follow the user from library to library.
/// </summary>
public sealed record AppSettings
{
    /// <summary>The library the app opened last, or null (first run).</summary>
    public string? LastLibraryPath { get; init; }

    /// <summary>Whether "send originals to the Recycle Bin" starts on in the import options; remembered per user.</summary>
    public bool DeleteOriginals { get; init; }

    /// <summary>Null follows the Windows animation effects setting (Off when they are off).</summary>
    public PlayInGrid? PlayInGrid { get; init; }

    /// <summary>Whether the tiles that play go on playing while the grid scrolls (off for a PC that stutters).</summary>
    /// <remarks>Not <c>init</c>: the source-generated reader sets those to false when the file has no such entry.</remarks>
    public bool PlayWhileScrolling { get; set; } = true;

    /// <summary>Whether an open folder shows the files of its subfolders too.</summary>
    /// <remarks>Not <c>init</c>: the source-generated reader sets those to false when the file has no such entry.</remarks>
    public bool IncludeSubfolders { get; set; } = true;

    /// <summary>Whether "Recreate folders in Curio" starts on in the import options.</summary>
    /// <remarks>Not <c>init</c>, as above.</remarks>
    public bool RecreateFolders { get; set; } = true;

    /// <summary>The name pattern of the last export.</summary>
    /// <remarks>Not <c>init</c>, like <see cref="IncludeSubfolders"/>.</remarks>
    public string ExportPattern { get; set; } = "{name}";

    /// <summary>The theme, by its key; a word this version does not know means the default one.</summary>
    /// <remarks>Not <c>init</c>, like <see cref="IncludeSubfolders"/>.</remarks>
    public string Theme { get; set; } = "curio";

    /// <summary>"system", "light" or "dark"; anything else means "system".</summary>
    /// <remarks>A word and not an enum, so that a settings file of another version still loads. Not <c>init</c>.</remarks>
    public string ThemeMode { get; set; } = "system";

    // The four below are about updates (MU spec §7). A value of the wrong kind gives the default and not a corrupt file,
    // which would cost the last library too.

    /// <summary>Whether Curio looks for new versions by itself.</summary>
    /// <remarks>Not <c>init</c>, like <see cref="IncludeSubfolders"/>.</remarks>
    [JsonConverter(typeof(OnUnlessSaidOtherwise))]
    public bool GetUpdates { get; set; } = true;

    /// <summary>Whether test versions are offered too.</summary>
    [JsonConverter(typeof(OffUnlessSaidOtherwise))]
    public bool GetTestVersions { get; set; }

    /// <summary>When a look last got an answer, in ms since 1970; null for never.</summary>
    [JsonConverter(typeof(TimeOrNothing))]
    public long? LastUpdateLook { get; set; }

    /// <summary>The version that was about to be installed, written right before; cleared once it runs.</summary>
    [JsonConverter(typeof(TextOrNothing))]
    public string? UpdateTried { get; set; }
}

/// <summary>Source-generated JSON for <see cref="AppSettings"/> (NativeAOT: no reflection).</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
public sealed partial class AppJson : JsonSerializerContext;

/// <summary>Reads what is there when it is of the right kind, and passes over it when it is not.</summary>
public abstract class LenientConverter<T> : JsonConverter<T>
{
    public sealed override bool HandleNull => true;

    public sealed override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var value = Value(ref reader);
        // An object or a list has to be read to its end.
        reader.Skip();
        return value;
    }

    protected abstract T Value(ref Utf8JsonReader reader);
}

public sealed class OnUnlessSaidOtherwise : LenientConverter<bool>
{
    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) => writer.WriteBooleanValue(value);

    protected override bool Value(ref Utf8JsonReader reader) => reader.TokenType != JsonTokenType.False;
}

public sealed class OffUnlessSaidOtherwise : LenientConverter<bool>
{
    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) => writer.WriteBooleanValue(value);

    protected override bool Value(ref Utf8JsonReader reader) => reader.TokenType == JsonTokenType.True;
}

public sealed class TimeOrNothing : LenientConverter<long?>
{
    public override void Write(Utf8JsonWriter writer, long? value, JsonSerializerOptions options)
    {
        if (value is { } time) writer.WriteNumberValue(time);
        else writer.WriteNullValue();
    }

    protected override long? Value(ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var time) ? time : null;
}

public sealed class TextOrNothing : LenientConverter<string?>
{
    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) => writer.WriteStringValue(value);

    protected override string? Value(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.String) return null;
        try
        {
            return reader.GetString();
        }
        catch (InvalidOperationException)
        {
            // Text that is no text (half of a surrogate pair).
            return null;
        }
    }
}
