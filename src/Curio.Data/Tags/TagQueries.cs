using Curio.Core.Tags;

namespace Curio.Data.Tags;

/// <summary>A tag as read for the screen. <paramref name="MatchCount"/> counts the files a rule brings to it too; null: not counted.</summary>
public sealed record TagInfo(long Id, TagRef Ref, string Display, long FileCount, long? MatchCount);
