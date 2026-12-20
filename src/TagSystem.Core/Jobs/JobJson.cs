using System.Text.Json.Serialization;

namespace TagSystem.Core.Jobs;

public sealed record ImportJobPayload(string SourcePath, string ArrivalName, bool DeleteOriginal);

/// <summary><c>thumbs_rebuild</c> job: regenerate every <c>t256</c> for files with an id above <paramref name="AfterId"/> (0: all, after clearing <c>thumbs.db</c>).</summary>
public sealed record ThumbRebuildPayload(long AfterId);

[JsonSerializable(typeof(ImportJobPayload))]
[JsonSerializable(typeof(ImportJobResult))]
[JsonSerializable(typeof(ThumbRebuildPayload))]
public sealed partial class JobJson : JsonSerializerContext;
