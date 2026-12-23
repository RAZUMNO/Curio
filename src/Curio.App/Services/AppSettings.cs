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
}

/// <summary>Source-generated JSON for <see cref="AppSettings"/> (NativeAOT: no reflection).</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
public sealed partial class AppJson : JsonSerializerContext;
