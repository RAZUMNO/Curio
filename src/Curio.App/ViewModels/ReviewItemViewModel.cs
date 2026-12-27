using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Curio.App.Resources;
using Curio.Core.Folders;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Library;
using Curio.Core.Text;
using Curio.Data.Repositories;
using Curio.Data.Sql;

namespace Curio.App.ViewModels;

/// <summary>What a held item matches, as found when the list was read.</summary>
public enum ReviewMatchKind { File, TrashedFile, Held, Deleted, Skipped, Replaced, None }

/// <summary>A file's facts, as the comparison shows them.</summary>
public sealed record ReviewFacts(string Name, long Size, int? Width, int? Height);

/// <summary>
/// The other side of a held item: a library file (<see cref="FileId"/>), another item waiting here (<see cref="Staged"/>),
/// or a file that is gone, known by <see cref="Hash"/> (hex).
/// </summary>
public sealed record ReviewMatch(ReviewMatchKind Kind, long? FileId = null, ReviewItem? Staged = null, string? Hash = null)
{
    /// <summary>Null when the other side is gone.</summary>
    public ReviewFacts? Facts { get; init; }
}

/// <summary>One row of Import review, as read from the library (off the UI thread).</summary>
public sealed record ReviewEntry(ReviewItem Item, ReviewMatch Match, bool FromLibraryCheck)
{
    /// <summary>The folders it goes to when it is taken in, as text; null: none.</summary>
    public string? Place { get; init; }
}

/// <summary>A held newcomer in the Review list.</summary>
public sealed partial class ReviewItemViewModel : ObservableObject
{
    internal ReviewItemViewModel(ReviewEntry entry)
    {
        Entry = entry;
        Id = entry.Item.Id;
        Kind = entry.Item.Kind;
        Name = NameText.Of(entry.Item.ArrivalName);
        var own = DisplayText.SplitName(DisplayText.SanitizeName(entry.Item.ArrivalName)).Extension;
        RealType = string.Equals(own, entry.Item.File.Ext, StringComparison.OrdinalIgnoreCase)
            ? null
            : Format(Strings.ReviewRealType, entry.Item.File.Ext);
        Explanation = Explain(entry);
        Place = Goes(entry);
        Warning = entry.FromLibraryCheck || IsFromRestore(entry.Item) ? Strings.ReviewOnlyCopy : null;
    }

    public long Id { get; }

    public string Kind { get; }

    public string Name { get; }

    /// <summary>Says the file's own type when the name's extension differs.</summary>
    public string? RealType { get; }

    public bool HasRealType => RealType is not null;

    /// <summary>For a file the library check held: Curio has its only copy.</summary>
    public string? Warning { get; }

    public bool HasWarning => Warning is not null;

    [ObservableProperty]
    public partial string Explanation { get; private set; }

    /// <summary>Why the last action on this item failed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    public partial string? Problem { get; internal set; }

    public bool HasProblem => Problem is not null;

    /// <summary>The pictures and facts, while this is the only selected item of a shown list; else null.</summary>
    [ObservableProperty]
    public partial ReviewComparisonViewModel? Comparison { get; internal set; }

    public string AccessibleName => string.Join(' ', new[] { Name, RealType, Explanation, Place, Warning, Problem }.Where(t => t is not null));

    /// <summary>"Goes to Art/Fate", for a file that was imported into a folder.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlace))]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    public partial string? Place { get; private set; }

    public bool HasPlace => Place is not null;

    private static string? Goes(ReviewEntry entry) => entry.Place is { } place ? Format(Strings.ImportReviewGoesTo, place) : null;

    /// <summary>
    /// The paths of the targets as the import would make them: below the parent, or from the top once the parent is deleted.
    /// </summary>
    internal static string? PlaceOf(IReadOnlyList<FolderTarget> targets, FolderTree tree)
    {
        var places = new List<string>(targets.Count);
        foreach (var target in targets)
        {
            IReadOnlyList<string> above = target.ParentFolderId is { } parent && tree.Get(parent) is not null ? tree.PathOf(parent) : [];
            var path = string.Join('/', above.Concat(target.Path));
            if (path.Length > 0) places.Add(DisplayText.SanitizeName(path));
        }

        return places.Count == 0 ? null : string.Join(", ", places.Distinct());
    }

    public int? Distance => Entry.Item.Distance;

    public long? MatchFileId => Entry.Match.FileId;

    public string? SourcePath => Entry.Item.SourcePath;

    internal ReviewEntry Entry { get; private set; }

    /// <summary>A later reading of the same row: what it matches may have changed.</summary>
    internal void Update(ReviewEntry entry)
    {
        Entry = entry;
        Explanation = Explain(entry);
        Place = Goes(entry);
        OnPropertyChanged(nameof(AccessibleName));
    }

    // A look-alike always has a distance; without one it is a file a restored database did not know (LibraryCheck).
    private static bool IsFromRestore(ReviewItem item) => item.Kind == ImportReasons.NearMatch && item.Distance is null;

    private static string Explain(ReviewEntry e) => e.Item.Kind switch
    {
        _ when IsFromRestore(e.Item) => Strings.ReviewFromRestore,
        ImportReasons.InTrash => e.Match.Kind switch
        {
            ReviewMatchKind.TrashedFile => Strings.ReviewInTrash,
            ReviewMatchKind.File => Strings.ReviewTrashRestored,
            _ => Strings.ReviewTrashPurged,
        },
        ImportReasons.PreviouslyDeleted when !e.FromLibraryCheck => Strings.ReviewPreviouslyDeleted,
        ImportReasons.PreviouslyDeleted => e.Match.Kind switch
        {
            ReviewMatchKind.Skipped => Strings.ReviewFoundSkipped,
            ReviewMatchKind.Replaced => Strings.ReviewFoundReplaced,
            _ => Strings.ReviewFoundInStorage,
        },
        _ => Format(e.Match.Kind switch
        {
            ReviewMatchKind.File => Strings.ReviewNearFile,
            ReviewMatchKind.TrashedFile => Strings.ReviewNearTrashed,
            ReviewMatchKind.Held => Strings.ReviewNearHeld,
            ReviewMatchKind.Skipped => Strings.ReviewNearSkipped,
            ReviewMatchKind.Replaced => Strings.ReviewNearReplaced,
            _ => Strings.ReviewNearDeleted,
        }, e.Item.Distance ?? 0),
    };

    private static string Format(string format, object value) => string.Format(CultureInfo.CurrentCulture, format, value);

    /// <summary>Reads the list, newest first, and what each item matches. Blocking: call it on a worker.</summary>
    internal static List<ReviewEntry> Read(Microsoft.Data.Sqlite.SqliteConnection c, LibraryLayout layout, FolderTree tree)
    {
        var items = ImportReviewRepository.List(c);
        var heldBySha = items.GroupBy(i => i.File.Sha256).ToDictionary(g => g.Key, g => g.ToList());
        return [.. items.Reverse().Select(i => new ReviewEntry(i, Resolve(c, i, heldBySha), IsFromLibraryCheck(i, layout))
        {
            Place = PlaceOf(i.FolderTargets, tree),
        })];
    }

    private static ReviewMatch Resolve(Microsoft.Data.Sqlite.SqliteConnection c, ReviewItem item, Dictionary<Hash256, List<ReviewItem>> held)
    {
        if (IsFromRestore(item)) return new ReviewMatch(ReviewMatchKind.None);
        var row = item.MatchFileId is long id ? FilesRepository.GetById(c, null, id) : null;
        Hash256? sha = item.MatchHash is { } bytes ? Hash256.FromBytes(bytes) : null;
        // A newcomer that looked like another held one finds it stored by now, or still waiting.
        if (row is null && sha is { } s && item.Kind == ImportReasons.NearMatch) row = FilesRepository.GetBySha(c, null, s);
        if (row is not null)
        {
            return new ReviewMatch(row.Status == "trashed" ? ReviewMatchKind.TrashedFile : ReviewMatchKind.File, row.Id)
            {
                Facts = FactsOf(c, row),
            };
        }
        if (sha is not { } hash) return new ReviewMatch(ReviewMatchKind.Deleted);
        if (held.TryGetValue(hash, out var same) && same.FirstOrDefault(h => h.Id != item.Id) is { } other)
        {
            return new ReviewMatch(ReviewMatchKind.Held, Staged: other)
            {
                Facts = new ReviewFacts(NameText.Of(other.ArrivalName), other.File.Size, other.File.Width, other.File.Height),
            };
        }
        var known = KnownHashesRepository.Get(c, null, HashAlgo.Sha256, hash.ToArray());
        var gone = known?.Status switch
        {
            KnownHashStatus.Ignored => ReviewMatchKind.Skipped,
            KnownHashStatus.Replaced => ReviewMatchKind.Replaced,
            _ => ReviewMatchKind.Deleted,
        };
        return new ReviewMatch(gone, Hash: hash.ToHex());
    }

    // The name is the first the file arrived with, as the grid's.
    private static ReviewFacts FactsOf(Microsoft.Data.Sqlite.SqliteConnection c, FileRow row)
    {
        using var cmd = c.Cmd("SELECT width, height, (SELECT name FROM file_names WHERE file_id = files.id ORDER BY id LIMIT 1) "
            + "FROM files WHERE id = $id").P("$id", row.Id);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return new ReviewFacts(row.Ext, row.Size, null, null);
        return new ReviewFacts(r.IsDBNull(2) ? $"{row.Sha256.ToHex()}.{row.Ext}" : NameText.Of(r.GetString(2)), row.Size,
            r.IsDBNull(0) ? null : r.GetInt32(0), r.IsDBNull(1) ? null : r.GetInt32(1));
    }

    // The library check holds a file it found in the store: its "source" is that store file, named by its own hash in its
    // shard folder (a files-root move since then changes only what comes before).
    private static bool IsFromLibraryCheck(ReviewItem item, LibraryLayout layout)
    {
        if (item.Kind != ImportReasons.PreviouslyDeleted || item.SourcePath is not { } source) return false;
        var stored = layout.StoredPath(item.File.Sha256, item.File.Ext);
        var name = Path.GetFileName(stored);
        return item.ArrivalName == name && Path.GetFileName(source) == name
               && Path.GetFileName(Path.GetDirectoryName(source)) == LibraryLayout.Shard(item.File.Sha256);
    }
}
