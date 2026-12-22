using Curio.Core.Tags;

namespace Curio.App.ViewModels;

internal static class SearchText
{
    public static string QuoteTag(TagRef tag) => $"tag:\"{tag}\"";
}
