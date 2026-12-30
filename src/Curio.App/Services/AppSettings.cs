using System.Text.Json;
using System.Text.Json.Serialization;

namespace Curio.App.Services;

/// <summary>How animated files play in the grid (spec §15); stored by name.</summary>
public enum PlayInGrid { Off, GifsOnly, GifsAndVideos }

/// <summary>
/// The settings of the app itself, kept per user outside any library (<see cref="AppSettingsStore"/>): the library to
/// open at start, and the choices that follow the user from library to library.
/// <para>
/// The file may be of an older or a newer Curio, or edited by hand. An entry of the wrong kind, or a word that is not known,
/// gives that entry's default and not a corrupt file, which would cost all the others, the last library among them. Every
/// entry here needs a converter for this.
/// </para>
/// </summary>
public sealed record AppSettings
{
    /// <summary>The library the app opened last, or null (first run).</summary>
    [JsonConverter(typeof(TextOrNothing))]
    public string? LastLibraryPath { get; init; }

    /// <summary>Whether "send originals to the Recycle Bin" starts on in the import options; remembered per user.</summary>
    [JsonConverter(typeof(OffUnlessSaidOtherwise))]
    public bool DeleteOriginals { get; init; }

    /// <summary>Null follows the Windows animation effects setting (Off when they are off).</summary>
    [JsonConverter(typeof(PlayInGridOrSystem))]
    public PlayInGrid? PlayInGrid { get; init; }

    /// <summary>Whether the tiles that play go on playing while the grid scrolls (off for a PC that stutters).</summary>
    /// <remarks>Not <c>init</c>: the source-generated reader sets those to false when the file has no such entry.</remarks>
    [JsonConverter(typeof(OnUnlessSaidOtherwise))]
    public bool PlayWhileScrolling { get; set; } = true;

    /// <summary>Whether an open folder shows the files of its subfolders too.</summary>
    /// <remarks>Not <c>init</c>: the source-generated reader sets those to false when the file has no such entry.</remarks>
    [JsonConverter(typeof(OnUnlessSaidOtherwise))]
    public bool IncludeSubfolders { get; set; } = true;

    /// <summary>Whether "Recreate folders in Curio" starts on in the import options.</summary>
    /// <remarks>Not <c>init</c>, as above.</remarks>
    [JsonConverter(typeof(OnUnlessSaidOtherwise))]
    public bool RecreateFolders { get; set; } = true;

    /// <summary>The name pattern of the last export.</summary>
    /// <remarks>Not <c>init</c>, like <see cref="IncludeSubfolders"/>.</remarks>
    [JsonConverter(typeof(TextOrNothing))]
    public string ExportPattern { get; set => field = value ?? "{name}"; } = "{name}";

    /// <summary>The theme, by its key; a word this version does not know means the default one.</summary>
    /// <remarks>Not <c>init</c>, like <see cref="IncludeSubfolders"/>.</remarks>
    [JsonConverter(typeof(TextOrNothing))]
    public string Theme { get; set => field = value ?? "curio"; } = "curio";

    /// <summary>"system", "light" or "dark"; anything else means "system".</summary>
    /// <remarks>A word and not an enum, so that the word of another version is kept. Not <c>init</c>.</remarks>
    [JsonConverter(typeof(TextOrNothing))]
    public string ThemeMode { get; set => field = value ?? "system"; } = "system";

    /// <summary>
    /// The fonts the user was asked about downloading, by their keys with a space between, whatever the answer was: each
    /// is asked about once.
    /// </summary>
    /// <remarks>A text and not a list: the record compares by value. Not <c>init</c>, like <see cref="IncludeSubfolders"/>.</remarks>
    [JsonConverter(typeof(TextOrNothing))]
    public string FontsAsked { get; set => field = value ?? ""; } = "";

    /// <summary>Whether the user was asked about the font of <paramref name="key"/>.</summary>
    public bool WasAskedAbout(string key) => FontsAsked.Split(' ').Contains(key);

    // The six below are about updates (MU spec §7).

    /// <summary>Whether Curio looks for new versions by itself.</summary>
    /// <remarks>Not <c>init</c>, like <see cref="IncludeSubfolders"/>.</remarks>
    [JsonConverter(typeof(OnUnlessSaidOtherwise))]
    public bool GetUpdates { get; set; } = true;

    /// <summary>
    /// Whether test versions are offered too. Null: it goes by whether the running version is one. So for who never chose, and
    /// for who switched it on while a test version ran.
    /// </summary>
    [JsonConverter(typeof(OnOffOrNothing))]
    public bool? GetTestVersions { get; set; }

    /// <summary>When a look last got an answer, in ms since 1970; null for never.</summary>
    [JsonConverter(typeof(TimeOrNothing))]
    public long? LastUpdateLook { get; set; }

    /// <summary>The version that was about to be installed, written right before; cleared once it runs.</summary>
    [JsonConverter(typeof(TextOrNothing))]
    public string? UpdateTried { get; set; }

    /// <summary>The version the mark below was seen for.</summary>
    [JsonConverter(typeof(TextOrNothing))]
    public string? UpdateMarkSeenFor { get; set; }

    /// <summary>GitHub showed that version as a test version.</summary>
    /// <remarks>Not <c>init</c>, like <see cref="IncludeSubfolders"/>.</remarks>
    [JsonConverter(typeof(OffUnlessSaidOtherwise))]
    public bool UpdateMarkIsTest { get; set; }

    /// <summary>
    /// The entries that this version does not know, written back as they are: an older Curio must not drop the settings of
    /// a newer one.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; set; }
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

public sealed class OnOffOrNothing : LenientConverter<bool?>
{
    public override void Write(Utf8JsonWriter writer, bool? value, JsonSerializerOptions options)
    {
        if (value is { } on) writer.WriteBooleanValue(on);
        else writer.WriteNullValue();
    }

    protected override bool? Value(ref Utf8JsonReader reader) => reader.TokenType switch
    {
        JsonTokenType.True => true,
        JsonTokenType.False => false,
        _ => null,
    };
}

/// <summary>By name, or by number as a file edited by hand may have it; anything else follows Windows (null).</summary>
public sealed class PlayInGridOrSystem : LenientConverter<PlayInGrid?>
{
    public override void Write(Utf8JsonWriter writer, PlayInGrid? value, JsonSerializerOptions options)
    {
        if (value is { } play && Enum.IsDefined(play)) writer.WriteStringValue(play.ToString());
        else writer.WriteNullValue();
    }

    protected override PlayInGrid? Value(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Number)
        {
            return reader.TryGetInt32(out var number) && Enum.IsDefined((PlayInGrid)number) ? (PlayInGrid)number : null;
        }

        var word = TextOrNothing.Text(ref reader);
        foreach (var play in Enum.GetValues<PlayInGrid>())
        {
            if (string.Equals(word, play.ToString(), StringComparison.OrdinalIgnoreCase)) return play;
        }

        return null;
    }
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

    protected override string? Value(ref Utf8JsonReader reader) => Text(ref reader);

    internal static string? Text(ref Utf8JsonReader reader)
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
