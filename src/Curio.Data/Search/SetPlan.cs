using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Curio.Core.Folders;
using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Search;

/// <summary>In a planned query: the files of <see cref="SetPlan.Terms"/>[<see cref="Slot"/>].</summary>
internal sealed record SetNode(int Slot) : SearchNode;

/// <summary>
/// A query with its tag, pattern, tag count, rating and folder terms worked out as file sets (spec §5.3): each largest part made
/// only of such terms is one <see cref="SetTerm"/>, the rest stays as M1b's tree. The plan holds its sets, so every
/// statement built from it sees the same files whatever is edited meanwhile.
/// </summary>
internal sealed class SetPlan
{
    /// <summary>A pattern that fits more tags than this is read as one set, not one per tag.</summary>
    private const int TagsPerPattern = 200;

    /// <summary>A folder with more folders than this in it is read as one set, not one per folder.</summary>
    private const int FoldersPerTerm = 200;

    private SetPlan(SearchNode query, IReadOnlyList<SetTerm> terms)
    {
        Query = query;
        Terms = terms;
        ListSlot = SqlCompiler.IsListDriven(query) ? null : TopSlot(query);
        if (ListSlot is { } slot && (terms[slot].Not || terms[slot].Set.Count == 0)) ListSlot = null;
    }

    /// <summary>The query with a <see cref="SetNode"/> where the set terms were. In an AND the plain terms come first.</summary>
    public SearchNode Query { get; }

    public IReadOnlyList<SetTerm> Terms { get; }

    /// <summary>
    /// The one set that may drive the search as a list of ids: an AND term at the top, not negated and not empty, in a
    /// query that no other list drives (a hash, a name). Null when there is none.
    /// </summary>
    public int? ListSlot { get; }

    public static bool Needs(SearchNode? query) => query switch
    {
        AndNode and => and.Terms.Any(Needs),
        OrNode or => or.Terms.Any(Needs),
        NotNode not => Needs(not.Term),
        PredicateNode { Predicate: var p } => IsSetPredicate(p),
        _ => false,
    };

    /// <summary>Reads the tags and folders the query names and their files. Blocks on SQLite: call it on a worker.</summary>
    public static async Task<SetPlan> BuildAsync(SearchNode query, TagIndex index, SqliteDatabase db, CancellationToken ct)
    {
        var predicates = new HashSet<Predicate>();
        Collect(query, predicates);
        var wanted = Keys(predicates, index.Graph, index.Folders, db, ct);   // one tree for the whole plan
        var sets = await index.GetAsync([.. wanted.Values.SelectMany(w => w.Keys).Distinct()], ct).ConfigureAwait(false);
        var values = wanted.ToDictionary(
            w => w.Key, w => new SetTerm(FileSet.Union([.. w.Value.Keys.Select(k => sets[k])]), w.Value.Not));

        var terms = new List<SetTerm>();
        var (node, term) = Fold(query, values, terms, ct);
        return new SetPlan(node ?? Leaf(term!.Value, terms), terms);
    }

    private static bool IsSetPredicate(Predicate p) => p is TagPredicate or TagPatternPredicate or TagCountPredicate or RatingPredicate
        or FolderPredicate or FolderIdPredicate;

    private static void Collect(SearchNode node, HashSet<Predicate> into)
    {
        switch (node)
        {
            case AndNode and:
                foreach (var t in and.Terms) Collect(t, into);
                break;
            case OrNode or:
                foreach (var t in or.Terms) Collect(t, into);
                break;
            case NotNode not: Collect(not.Term, into); break;
            case PredicateNode p when IsSetPredicate(p.Predicate): into.Add(p.Predicate); break;
        }
    }

    // What each predicate reads from the index, and whether it matches the files outside that.
    private static Dictionary<Predicate, (SetKey[] Keys, bool Not)> Keys(
        HashSet<Predicate> predicates, TagGraph graph, FolderTree folders, SqliteDatabase db, CancellationToken ct)
    {
        var wanted = new Dictionary<Predicate, (SetKey[], bool)>();
        using var c = db.OpenReader();
        var named = Named(c, [.. predicates.OfType<TagPredicate>()]);
        foreach (var predicate in predicates)
        {
            ct.ThrowIfCancellationRequested();
            wanted[predicate] = predicate switch
            {
                TagPredicate t => (PerTag(Expand(graph, named[t.Name].Where(x => t.Group is null || x.Group == t.Group).Select(x => x.Id))), false),
                TagPatternPredicate p => (Pattern(Expand(graph, Matching(c, p))), false),
                RatingPredicate r => Rating(r.Rating),
                TagCountPredicate n => Count(n.Op, n.Value),
                FolderPredicate { Path: null } => InNoFolder(),
                FolderPredicate f => (Folders(folders.Find(f.Path) is { } found ? folders.WithDescendants(found.Id) : []), false),
                FolderIdPredicate f => (Folders(f.WithSubfolders ? folders.WithDescendants(f.Folder) : folders.Get(f.Folder) is null ? [] : [f.Folder]), false),
                _ => throw new ArgumentException($"Unknown set predicate {predicate.GetType().Name}.", nameof(predicates)),
            };
        }

        return wanted;
    }

    private static ILookup<string, (long Id, string Group)> Named(SqliteConnection c, TagPredicate[] predicates)
    {
        var found = new List<(long Id, string Group, string Name)>();
        if (predicates.Length > 0)
        {
            using var cmd = c.Cmd("""
                SELECT t.id, g.name, t.name FROM tags t JOIN tag_groups g ON g.id = t.group_id
                 WHERE t.name IN (SELECT value FROM json_each($names))
                """).P("$names", Json(predicates.Select(p => p.Name).Distinct()));
            using var r = cmd.ExecuteReader();
            while (r.Read()) found.Add((r.GetInt64(0), r.GetString(1), r.GetString(2)));
        }

        return found.ToLookup(f => f.Name, f => (f.Id, f.Group), StringComparer.Ordinal);
    }

    private static List<long> Matching(SqliteConnection c, TagPatternPredicate pattern)
    {
        using var cmd = c.Cmd("""
            SELECT t.id FROM tags t JOIN tag_groups g ON g.id = t.group_id
             WHERE t.name LIKE $pattern ESCAPE '\' AND ($group IS NULL OR g.name = $group)
            """)
            .P("$pattern", string.Join('%', pattern.Parts.Select(SqlCompiler.EscapeLike))).P("$group", pattern.Group);
        using var r = cmd.ExecuteReader();
        var ids = new List<long>();
        while (r.Read()) ids.Add(r.GetInt64(0));
        return ids;
    }

    // Every tag whose files show one of these, ascending.
    private static long[] Expand(TagGraph graph, IEnumerable<long> tags) => [.. tags.SelectMany(graph.Expand).Distinct().Order()];

    private static SetKey[] PerTag(long[] tags) => [.. tags.Select(t => (SetKey)new SetKey.Tag(t))];

    private static SetKey[] Pattern(long[] tags) => tags.Length <= TagsPerPattern
        ? PerTag(tags)
        : [new SetKey.Query(SetSource.Tags,
            "SELECT DISTINCT file_id FROM file_tags WHERE tag_id IN (SELECT value FROM json_each($v)) ORDER BY file_id", TagRows.Json(tags))];

    private static SetKey[] Folders(IReadOnlyList<long> folders) => folders.Count <= FoldersPerTerm
        ? [.. folders.Select(f => (SetKey)new SetKey.Folder(f))]
        : [new SetKey.Query(SetSource.Folders,
            "SELECT DISTINCT file_id FROM folder_files WHERE folder_id IN (SELECT value FROM json_each($v)) ORDER BY file_id", TagRows.Json(folders))];

    // As for rating:none: the set holds the files that are in a folder, because an import adds others without telling the index.
    private static (SetKey[], bool) InNoFolder() =>
        ([new SetKey.Query(SetSource.Folders, "SELECT DISTINCT file_id FROM folder_files ORDER BY file_id", "")], true);

    // "none" is every file that is not rated: an import adds such files without telling the index.
    private static (SetKey[], bool) Rating(FileRating? rating) => rating is { } r
        ? ([new SetKey.Query(SetSource.Ratings, "SELECT id FROM files WHERE rating = CAST($v AS INTEGER) ORDER BY id", Number((long)r))], false)
        : ([new SetKey.Query(SetSource.Ratings, "SELECT id FROM files WHERE rating IS NOT NULL ORDER BY id", "")], true);

    // A set never holds files with no tag, because an import adds them without telling the index: when 0 satisfies the
    // term, the set is of the files it does not match.
    private static (SetKey[], bool) Count(CompareOp op, long value)
    {
        var (text, opposite, zero) = op switch
        {
            CompareOp.Eq => ("=", "<>", 0 == value),
            CompareOp.Lt => ("<", ">=", 0 < value),
            CompareOp.Gt => (">", "<=", 0 > value),
            CompareOp.Le => ("<=", ">", 0 <= value),
            CompareOp.Ge => (">=", "<", 0 >= value),
            _ => throw new ArgumentOutOfRangeException(nameof(op), op, "Unknown compare operator."),
        };
        var sql = $"SELECT id FROM files WHERE tag_count {(zero ? opposite : text)} CAST($v AS INTEGER) ORDER BY id";
        return ([new SetKey.Query(SetSource.Counts, sql, Number(value))], zero);
    }

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Json(IEnumerable<string> values)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartArray();
            foreach (var value in values) json.WriteStringValue(value);
            json.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    // A node of only set terms becomes one term; any other becomes a node whose set parts are leaves.
    private static (SearchNode? Node, SetTerm? Term) Fold(
        SearchNode node, IReadOnlyDictionary<Predicate, SetTerm> values, List<SetTerm> terms, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        switch (node)
        {
            case PredicateNode p when IsSetPredicate(p.Predicate): return (null, values[p.Predicate]);
            case NotNode not:
                var (inner, term) = Fold(not.Term, values, terms, ct);
                return term is { } negated ? (null, negated.Negate()) : (new NotNode(inner!), null);
            case AndNode and: return Group(Flatten<AndNode>(and.Terms, a => a.Terms), SetTerm.And, c => new AndNode(c), values, terms, ct);
            case OrNode or: return Group(Flatten<OrNode>(or.Terms, o => o.Terms), SetTerm.Or, c => new OrNode(c), values, terms, ct);
            default: return (node, null);
        }
    }

    private static (SearchNode?, SetTerm?) Group(
        IEnumerable<SearchNode> children, Func<SetTerm, SetTerm, SetTerm> join, Func<SearchNode[], SearchNode> make,
        IReadOnlyDictionary<Predicate, SetTerm> values, List<SetTerm> terms, CancellationToken ct)
    {
        var others = new List<SearchNode>();
        SetTerm? sets = null;
        foreach (var child in children)
        {
            var (node, term) = Fold(child, values, terms, ct);
            if (term is { } t) sets = sets is { } s ? join(s, t) : t;
            else others.Add(node!);
        }

        if (sets is not { } all) return (make([.. others]), null);
        if (others.Count == 0) return (null, all);
        // SQLite tests terms as written, and a call into .NET costs far more than a comparison: the sets go last.
        return (make([.. others.OrderBy(HasSet), Leaf(all, terms)]), null);
    }

    private static IEnumerable<SearchNode> Flatten<T>(IEnumerable<SearchNode> nodes, Func<T, IReadOnlyList<SearchNode>> of)
        where T : SearchNode =>
        nodes.SelectMany(n => n is T same ? Flatten(of(same), of) : [n]);

    private static SetNode Leaf(SetTerm term, List<SetTerm> terms)
    {
        terms.Add(term);
        return new SetNode(terms.Count - 1);
    }

    private static bool HasSet(SearchNode node) => node switch
    {
        SetNode => true,
        AndNode and => and.Terms.Any(HasSet),
        OrNode or => or.Terms.Any(HasSet),
        NotNode not => HasSet(not.Term),
        _ => false,
    };

    // The folding left at most one set leaf among the top AND terms.
    private static int? TopSlot(SearchNode query) => query switch
    {
        SetNode set => set.Slot,
        AndNode and => and.Terms.OfType<SetNode>().Select(s => (int?)s.Slot).FirstOrDefault(),
        _ => null,
    };
}
