using Curio.Core.Folders;
using Curio.Core.Tags;

namespace Curio.Core.Search;

/// <summary>A node of a parsed search query (spec §11). Terms separated by whitespace are ANDed; a group's <c>|</c> is OR.</summary>
public abstract record SearchNode;

/// <summary>All of <see cref="Terms"/> match. Equality compares the terms one by one (a record would compare the list reference).</summary>
public sealed record AndNode(IReadOnlyList<SearchNode> Terms) : SearchNode
{
    public bool Equals(AndNode? other) => other is not null && Terms.SequenceEqual(other.Terms);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var term in Terms) hash.Add(term);
        return hash.ToHashCode();
    }
}

/// <summary>Any of <see cref="Terms"/> matches. Equality compares the terms one by one.</summary>
public sealed record OrNode(IReadOnlyList<SearchNode> Terms) : SearchNode
{
    public bool Equals(OrNode? other) => other is not null && Terms.SequenceEqual(other.Terms);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var term in Terms) hash.Add(term);
        return hash.ToHashCode() ^ 0x4F52;
    }
}

/// <summary><c>-term</c> or <c>-( … )</c>: matches what <see cref="Term"/> does not.</summary>
public sealed record NotNode(SearchNode Term) : SearchNode;

/// <summary>A leaf: one predicate.</summary>
public sealed record PredicateNode(Predicate Predicate) : SearchNode;

/// <summary>One search predicate. Task 10 compiles each to SQL.</summary>
public abstract record Predicate;

/// <summary><c>type:image|video|animation|&lt;format&gt;</c>. <see cref="Format"/> is the lowercase extension when <see cref="Filter"/> is <see cref="TypeFilter.Format"/>.</summary>
public sealed record TypePredicate(TypeFilter Filter, string? Format) : Predicate;

/// <summary>
/// <c>width:</c>, <c>height:</c>, <c>size:</c>, <c>duration:</c>. <see cref="Value"/> is in base units (px, bytes, ms);
/// <see cref="Unit"/> is the precision of an equality: the size of the unit that was typed (1 for px, bytes and ms), divided
/// by ten for each decimal digit typed (<c>1.5mb</c> is 0.1 MB, <c>1.25s</c> is 10 ms), never below 1.
/// <see cref="CompareOp.Eq"/> with <c>Unit &gt; 1</c> means "rounds to this value at that precision".
/// </summary>
public sealed record ComparePredicate(CompareField Field, CompareOp Op, long Value, long Unit) : Predicate;

/// <summary><c>inbox</c>, <c>archived</c>, <c>trashed</c>.</summary>
public sealed record StatusPredicate(FileStatusFilter Status) : Predicate;

/// <summary><c>imported:</c>: a half-open UTC range in Unix milliseconds, [<see cref="FromMs"/>, <see cref="ToMs"/>). Open ends are <see cref="long.MinValue"/> / <see cref="long.MaxValue"/>.</summary>
public sealed record ImportedPredicate(long FromMs, long ToMs) : Predicate;

/// <summary><c>md5:</c>, <c>sha256:</c>, <c>pixel:</c>. Equality compares the bytes (a record would compare the array reference).</summary>
public sealed record HashPredicate(HashAlgoFilter Algo, byte[] Hash) : Predicate
{
    public bool Equals(HashPredicate? other) =>
        other is not null && Algo == other.Algo && Hash.AsSpan().SequenceEqual(other.Hash);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Algo);
        hash.AddBytes(Hash);
        return hash.ToHashCode();
    }
}

/// <summary><c>name:text</c> or <c>name:"text with spaces"</c>: a case-insensitive "contains" on the arrival name. The text keeps its case.</summary>
public sealed record NamePredicate(string Text) : Predicate;

/// <summary>
/// Files that show the tag <see cref="Name"/> (canonical). <see cref="Group"/> is the canonical group that was typed; null: the
/// name in any group.
/// </summary>
public sealed record TagPredicate(string? Group, string Name) : Predicate;

/// <summary>
/// <c>blue_*</c>, <c>*_eyes</c>, <c>artist:*</c>: any tag whose name fits. <see cref="Parts"/> is the canonical text between
/// the stars, one more than there are stars. Equality compares the parts (a record would compare the list reference).
/// </summary>
public sealed record TagPatternPredicate(string? Group, IReadOnlyList<string> Parts) : Predicate
{
    public bool Equals(TagPatternPredicate? other) => other is not null && Group == other.Group && Parts.SequenceEqual(other.Parts);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Group);
        foreach (var part in Parts) hash.Add(part);
        return hash.ToHashCode();
    }
}

/// <summary><c>tags:</c>: the number of tags given to the file.</summary>
public sealed record TagCountPredicate(CompareOp Op, long Value) : Predicate;

/// <summary><c>rating:</c>: the file's rating; null is <c>rating:none</c>.</summary>
public sealed record RatingPredicate(FileRating? Rating) : Predicate;

/// <summary>
/// <c>folder:</c>: the files of the folder at <see cref="Path"/> (names from the top, as typed) and of those below it; null
/// is <c>folder:none</c>. Equality compares the names by their keys.
/// </summary>
public sealed record FolderPredicate(IReadOnlyList<string>? Path) : Predicate
{
    public bool Equals(FolderPredicate? other) =>
        other is not null && (Path is null || other.Path is null
            ? Path is null && other.Path is null
            : Path.Select(FolderName.Key).SequenceEqual(other.Path.Select(FolderName.Key), StringComparer.Ordinal));

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Path is null);
        foreach (var name in Path ?? []) hash.Add(FolderName.Key(name), StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

/// <summary>The folder that is open, by its id. Never from the parser.</summary>
public sealed record FolderIdPredicate(long Folder, bool WithSubfolders) : Predicate;

public enum TypeFilter { Image, Video, Animation, Format }

public enum CompareField { Width, Height, SizeBytes, DurationMs }

public enum CompareOp { Eq, Lt, Gt, Le, Ge }

public enum FileStatusFilter { Inbox, Archived, Trashed }

public enum HashAlgoFilter { Md5, Sha256, Pixel }

/// <summary>
/// One top-level term of the input, for the chip row under the search box: its span in the input, its raw text, and the
/// first error code found inside it (null when valid). An OR group is one chip.
/// </summary>
public sealed record SearchChip(int Start, int Length, string Text, string? ErrorCode);

/// <summary>
/// The parse of one search text. <see cref="Query"/> is null when any chip has an error; empty text gives
/// <c>AndNode([])</c> (matches everything). <see cref="Tags"/> lists every tag term and <see cref="Folders"/> every folder
/// term with a path, also beside an error.
/// </summary>
public sealed record ParseResult(
    SearchNode? Query, IReadOnlyList<SearchChip> Chips, IReadOnlyList<TagTerm> Tags, IReadOnlyList<FolderTerm> Folders);

/// <summary>
/// One tag term of the input, also inside a group or after a minus, for the unknown-tag warning and its fix.
/// <see cref="Chip"/> is an index into <see cref="ParseResult.Chips"/>; <see cref="Start"/> and <see cref="Length"/> are the
/// word in the input, without its minus.
/// </summary>
public sealed record TagTerm(int Chip, int Start, int Length, string? Group, string Name);

/// <summary>
/// One <c>folder:</c> term of the input, like a <see cref="TagTerm"/>: the span is the word without its minus, <c>folder:</c>
/// included.
/// </summary>
public sealed record FolderTerm(int Chip, int Start, int Length, IReadOnlyList<string> Path);
