using Curio.Core.Tags;
using Curio.Data.Tags;

namespace Curio.App.ViewModels;

/// <summary>How a typed name finds its tag, for the tag box and the naming window.</summary>
internal static class TagNaming
{
    /// <summary>What a name without a group means: the general tag of that name, else those of the groups that have it.</summary>
    public static async Task<IReadOnlyList<TagInfo>> FindBareAsync(
        ITagSource source, string name, IReadOnlyCollection<string> groups, CancellationToken ct)
    {
        if (await source.FindAsync("", name, ct).ConfigureAwait(false) is { } general) return [general];
        var found = new List<TagInfo>();
        foreach (var group in groups)
        {
            if (await source.FindAsync(group, name, ct).ConfigureAwait(false) is { } tag) found.Add(tag);
        }

        return found;
    }

    /// <summary>Why the text is no name: it is too long, not empty.</summary>
    public static bool IsTooLong(string rest) => TagName.CanonicalPart(rest).Trim('_').Length > TagName.MaxLength;
}
