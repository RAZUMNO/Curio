using Curio.Core.Updates;
using Curio.Online.Updates;

namespace Curio.Online.Downloads;

/// <summary>Gets a <see cref="PinnedFile"/> over HTTPS. The server is told Curio's name and version, and nothing else.</summary>
/// <param name="handler">
/// As for <see cref="ReleaseFeed"/>: no redirect by itself, no cookie and no credentials
/// (<see cref="ReleaseFeed.NewHandler"/>).
/// </param>
public sealed class PinnedDownload(HttpMessageHandler handler, Version current, TimeProvider? time = null)
{
    private readonly HttpsFetch _fetch = new(handler, ReleaseVersion.Text(current), time ?? TimeProvider.System);

    /// <summary>
    /// Writes <paramref name="what"/> to <paramref name="file"/>, whose folder is made if it is not there. The file
    /// appears whole and right, or what was there stays: it is written beside it first and then moved, so another Curio
    /// that does the same at the same time does no harm.
    /// </summary>
    /// <exception cref="UpdateException">The file could not be got or written; nothing is left behind.</exception>
    public async Task FetchAsync(PinnedFile what, string file, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(what);
        var part = $"{file}.{Guid.NewGuid():N}.tmp";
        try
        {
            if (Path.GetDirectoryName(file) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
            await _fetch.FileAsync(what.Address, part, what.Size, what.Sha256, null, ct);
            try
            {
                File.Move(part, file, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && File.Exists(file))
            {
                // Held open just now, most likely by another Curio that read what it wrote there itself.
                if (!what.Matches(await File.ReadAllBytesAsync(file, ct))) throw;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw UpdateException.OfFile(e);
        }
        finally
        {
            Delete(part);
        }
    }

    private static void Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Never made, or held by another program. Why the download failed is what gets told.
        }
    }
}
