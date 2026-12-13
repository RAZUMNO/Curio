using System.Text.Json.Serialization;

namespace TagSystem.Core.Jobs;

public sealed record ImportJobPayload(string SourcePath, string ArrivalName, bool DeleteOriginal);

[JsonSerializable(typeof(ImportJobPayload))]
public sealed partial class JobJson : JsonSerializerContext;
