using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Curio.Core.Files;
using Curio.Data.Sql;

namespace Curio.Data.Library;

/// <summary>Whose a files folder says it is (<see cref="LibraryMarker"/>).</summary>
internal enum MarkerVerdict
{
    /// <summary>The folder has no identity file: an older library, or the file was deleted.</summary>
    None,

    /// <summary>The identity file names this library.</summary>
    Ours,

    /// <summary>The identity file names another library.</summary>
    Foreign,

    /// <summary>There is an identity file, but it cannot be read, is too large or is malformed.</summary>
    Unreadable,
}

/// <param name="Move">The id of the files-root move that is writing into, or emptying, this folder; else null.</param>
/// <param name="Role">Which end of that move the folder is (<see cref="LibraryMarker.Source"/> or
/// <see cref="LibraryMarker.Target"/>); else null. Two paths that reach one folder read one role, so neither passes for the
/// other end.</param>
internal readonly record struct MarkerState(MarkerVerdict Verdict, string? Move = null, string? Role = null);

internal sealed record MarkerFile(
    [property: JsonPropertyName("library")] string? Library,
    [property: JsonPropertyName("move"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Move,
    [property: JsonPropertyName("role"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Role = null);

[JsonSerializable(typeof(MarkerFile))]
internal sealed partial class MarkerJson : JsonSerializerContext;

/// <summary>
/// <c>&lt;files root&gt;/.curio-library</c>: which library the folder belongs to, by the random id the library keeps in its
/// settings (<see cref="IdKey"/>; a copy or backup of <c>library.db</c> keeps it). This class alone reads, writes and judges
/// the file. It is not a stored file, and no scan of a files root takes it for one.
/// </summary>
internal static class LibraryMarker
{
    public const string FileName = ".curio-library";

    /// <summary>Raw settings row: the library's random id (<c>N</c> format).</summary>
    internal const string IdKey = "library_id";

    /// <summary>The role of the folder a move copies from.</summary>
    public const string Source = "source";

    /// <summary>The role of the folder a move copies to.</summary>
    public const string Target = "target";

    private const int Attempts = 4;
    private const int RetryDelayMs = 50;
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);
    private const int MaxBytes = 4096;
    private const string TempSuffix = ".tmp";

    public static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>The library's id, or null while it has none (nothing was marked with one yet).</summary>
    public static string? ReadId(SqliteConnection c) => SettingsRepository.Read(c, null, IdKey);

    /// <summary>True for the identity file and a temporary copy of it left by a crash.</summary>
    public static bool IsMarkerName(string name) =>
        string.Equals(name, FileName, StringComparison.OrdinalIgnoreCase)
        || (name.StartsWith(FileName + ".", StringComparison.OrdinalIgnoreCase) && name.EndsWith(TempSuffix, StringComparison.OrdinalIgnoreCase));

    /// <param name="libraryId">The library's id; a library without one owns no marked folder, so every mark reads
    /// <see cref="MarkerVerdict.Foreign"/> to it until it takes that id over (<see cref="LibrarySession.TakeOverIdAsync"/>).</param>
    public static MarkerState Read(IFileStore files, string root, string? libraryId)
    {
        var (owner, move, role, unreadable) = ReadFile(files, root);
        if (unreadable) return new MarkerState(MarkerVerdict.Unreadable);
        if (owner is null) return new MarkerState(MarkerVerdict.None);
        return new MarkerState(string.Equals(owner, libraryId, StringComparison.OrdinalIgnoreCase) ? MarkerVerdict.Ours : MarkerVerdict.Foreign, move, role);
    }

    /// <summary>The library id the folder's identity file names; null without a readable one.</summary>
    public static string? ReadOwner(IFileStore files, string root) => ReadFile(files, root).Owner;

    private static (string? Owner, string? Move, string? Role, bool Unreadable) ReadFile(IFileStore files, string root)
    {
        var path = Path.Combine(root, FileName);
        try
        {
            if (!files.Exists(path)) return (null, null, null, false);
            var buffer = new byte[MaxBytes + 1];
            int length;
            using (var stream = files.OpenRead(path)) length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (length > MaxBytes || JsonSerializer.Deserialize(buffer.AsSpan(0, length), MarkerJson.Default.MarkerFile) is not { Library: { } owner } marker
                || !Guid.TryParseExact(owner, "N", out _))
            {
                return (null, null, null, true);
            }

            return (owner, marker.Move, marker.Role, false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning($"'{path}' cannot be read: {e.Message}");
            return (null, null, null, true);
        }
    }

    /// <summary>
    /// Writes the identity file through a temporary file, flushed and then renamed over it, trying again while another
    /// program holds it (a virus scanner: Windows then refuses the rename). False (traced) when the folder does not take it,
    /// say a read-only one. Whether it may be written is the caller's to decide (<see cref="Read"/>).
    /// </summary>
    /// <param name="role">With <paramref name="move"/>: <see cref="Source"/> or <see cref="Target"/>.</param>
    public static bool TryWrite(IFileStore files, string root, string libraryId, string? move = null, string? role = null)
    {
        var path = Path.Combine(root, FileName);
        for (var attempt = 1; ; attempt++)
        {
            var temp = $"{path}.{Guid.NewGuid():N}{TempSuffix}";
            try
            {
                using (var stream = files.CreateNew(temp))
                {
                    stream.Write(JsonSerializer.SerializeToUtf8Bytes(new MarkerFile(libraryId, move, role), MarkerJson.Default.MarkerFile));
                    files.Flush(stream);
                }

                File.Move(temp, path, overwrite: true);   // IFileStore never overwrites
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                TryDelete(files, temp);
                // A sharing violation, or the access denial a rename over an open file gives.
                if (attempt < Attempts && (e is UnauthorizedAccessException || e.HResult is SharingViolation or LockViolation))
                {
                    Thread.Sleep(RetryDelayMs * attempt);
                    continue;
                }

                Trace.TraceWarning($"'{path}' cannot be written: {e.Message}");
                return false;
            }
        }
    }

    /// <summary>Removes the identity file of <paramref name="root"/>; traced when it stays.</summary>
    public static void Remove(IFileStore files, string root) => TryDelete(files, Path.Combine(root, FileName));

    private static void TryDelete(IFileStore files, string path)
    {
        try
        {
            if (files.Exists(path)) files.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"'{path}' stays: {e.Message}");
        }
    }
}
