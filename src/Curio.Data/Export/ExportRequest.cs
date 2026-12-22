using Curio.Core.Jobs;

namespace Curio.Data.Export;

/// <summary>What to export (spec §8): either <paramref name="Files"/>, in their order, or <paramref name="Folder"/>.</summary>
/// <param name="Target">The folder to write into.</param>
/// <param name="Subfolders">With <paramref name="Folder"/>: its subfolders too, which become folders in the target.</param>
/// <param name="Pattern">The name pattern, see <see cref="Core.Export.NamePattern"/>.</param>
/// <param name="TextFiles">A text file with the tags beside each file.</param>
public sealed record ExportRequest(
    string Target, IReadOnlyList<long>? Files, long? Folder, bool Subfolders, string Pattern, bool TextFiles)
{
    public ExportJobPayload ToPayload() => new(Target, Files, Folder, Subfolders, Pattern, TextFiles);

    public static ExportRequest From(ExportJobPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return new(payload.Target, payload.Files, payload.Folder, payload.Subfolders, payload.Pattern, payload.TextFiles);
    }
}
