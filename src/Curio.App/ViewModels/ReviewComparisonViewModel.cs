using System.Globalization;
using Curio.App.Resources;

namespace Curio.App.ViewModels;

/// <summary>
/// The selected newcomer beside what it matches, as the Review tab shows them: the two pictures
/// (<see cref="Peek"/>) and the facts of each, line by line. A fact that differs is marked, on both sides.
/// </summary>
public sealed class ReviewComparisonViewModel
{
    internal ReviewComparisonViewModel(ReviewEntry entry, ReviewPeekViewModel peek)
    {
        Peek = peek;
        Match = (entry.Match.Kind, entry.Match.FileId, entry.Match.Staged?.Id, entry.Match.Hash);
        var file = entry.Item.File;
        var mine = new ReviewFacts(peek.Name, file.Size, file.Width, file.Height);
        var theirs = entry.Match.Facts;
        (NewName, NewSize, NewDimensions) = Lines(mine);
        if (theirs is null) return;
        (MatchName, MatchSize, MatchDimensions) = Lines(theirs);
        NameDiffers = NewName != MatchName;
        SizeDiffers = mine.Size != theirs.Size;
        DimensionsDiffer = NewDimensions != null && MatchDimensions != null && NewDimensions != MatchDimensions;
    }

    public ReviewPeekViewModel Peek { get; }

    /// <summary>What it was made against.</summary>
    internal (ReviewMatchKind, long?, long?, string?) Match { get; }

    public string NewName { get; }

    public string NewSize { get; }

    public string? NewDimensions { get; }

    public string? MatchName { get; }

    public string? MatchSize { get; }

    public string? MatchDimensions { get; }

    /// <summary>The other side is a file that can still be looked at.</summary>
    public bool HasMatch => MatchName is not null;

    public bool NameDiffers { get; }

    public bool SizeDiffers { get; }

    public bool DimensionsDiffer { get; }

    private static (string Name, string Size, string? Dimensions) Lines(ReviewFacts facts) =>
        (facts.Name, InspectorViewModel.Size(facts.Size), facts is { Width: { } width, Height: { } height }
            ? string.Format(CultureInfo.CurrentCulture, Strings.InspectorDimensionsValue, width, height)
            : null);
}
