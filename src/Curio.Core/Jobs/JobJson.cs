using System.Text.Json.Serialization;

namespace Curio.Core.Jobs;

public sealed record ImportJobPayload(string SourcePath, string ArrivalName, bool DeleteOriginal);

/// <summary><c>thumbs_rebuild</c> job: regenerate every <c>t256</c> for files with an id above <paramref name="AfterId"/> (0: all, after clearing <c>thumbs.db</c>).</summary>
public sealed record ThumbRebuildPayload(long AfterId);

/// <summary><c>preview_loop</c> job: make the grid preview loop of one file.</summary>
public sealed record PreviewLoopPayload(long FileId);

[JsonSerializable(typeof(ImportJobPayload))]
[JsonSerializable(typeof(ImportJobResult))]
[JsonSerializable(typeof(ThumbRebuildPayload))]
[JsonSerializable(typeof(PreviewLoopPayload))]
public sealed partial class JobJson : JsonSerializerContext;
