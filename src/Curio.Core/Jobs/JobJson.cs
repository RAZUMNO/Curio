using System.Text.Json.Serialization;

namespace Curio.Core.Jobs;

public sealed record ImportJobPayload(string SourcePath, string ArrivalName, bool DeleteOriginal);

/// <summary><c>thumbs_rebuild</c> job: regenerate every <c>t256</c> for files with an id above <paramref name="AfterId"/> (0: all, after clearing <c>thumbs.db</c>).</summary>
public sealed record ThumbRebuildPayload(long AfterId);

/// <summary><c>preview_loop</c> job: make the grid preview loop of one file.</summary>
public sealed record PreviewLoopPayload(long FileId);

/// <summary><c>export</c> job: what to export, either <paramref name="Files"/> in their order or <paramref name="Folder"/>.</summary>
public sealed record ExportJobPayload(
    string Target, IReadOnlyList<long>? Files, long? Folder, bool Subfolders, string Pattern, bool TextFiles);

[JsonSerializable(typeof(ImportJobPayload))]
[JsonSerializable(typeof(ImportJobResult))]
[JsonSerializable(typeof(ThumbRebuildPayload))]
[JsonSerializable(typeof(PreviewLoopPayload))]
[JsonSerializable(typeof(ExportJobPayload))]
public sealed partial class JobJson : JsonSerializerContext;
