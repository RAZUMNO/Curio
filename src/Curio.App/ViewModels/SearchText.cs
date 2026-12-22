using Curio.Core.Tags;

namespace Curio.App.ViewModels;

/// <summary>How a tag is written in the search box.</summary>
internal static class SearchText
{
    public static string QuoteTag(TagRef tag) => $"tag:\"{tag}\"";
}
