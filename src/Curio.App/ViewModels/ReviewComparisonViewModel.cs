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
        if (theirs is null)
        {
            Say();
            return;
        }

        (MatchName, MatchSize, MatchDimensions) = Lines(theirs);
        NameDiffers = NewName != MatchName;
        SizeDiffers = mine.Size != theirs.Size;
        DimensionsDiffer = NewDimensions != null && MatchDimensions != null && NewDimensions != MatchDimensions;
        Say();
    }

    private void Say()
    {
        NewNameSaid = Said(Strings.ReviewFactName, NewName, NameDiffers);
        NewSizeSaid = Said(Strings.ReviewFactSize, NewSize, SizeDiffers);
        NewDimensionsSaid = Said(Strings.ReviewFactDimensions, NewDimensions, DimensionsDiffer);
        MatchNameSaid = Said(Strings.ReviewFactName, MatchName, NameDiffers);
        MatchSizeSaid = Said(Strings.ReviewFactSize, MatchSize, SizeDiffers);
        MatchDimensionsSaid = Said(Strings.ReviewFactDimensions, MatchDimensions, DimensionsDiffer);
    }

    // What a screen reader is told of a fact: what it is, and whether it differs, which the eye sees by its weight.
    private static string? Said(string what, string? value, bool differs)
    {
        if (value is null) return null;
        var said = string.Format(CultureInfo.CurrentCulture, what, value);
        return differs ? string.Format(CultureInfo.CurrentCulture, Strings.ReviewFactDiffers, said) : said;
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

    public string? NewNameSaid { get; private set; }

    public string? NewSizeSaid { get; private set; }

    public string? NewDimensionsSaid { get; private set; }

    public string? MatchNameSaid { get; private set; }

    public string? MatchSizeSaid { get; private set; }

    public string? MatchDimensionsSaid { get; private set; }

    private static (string Name, string Size, string? Dimensions) Lines(ReviewFacts facts) =>
        (facts.Name, InspectorViewModel.Size(facts.Size), facts is { Width: { } width, Height: { } height }
            ? string.Format(CultureInfo.CurrentCulture, Strings.InspectorDimensionsValue, width, height)
            : null);
}
