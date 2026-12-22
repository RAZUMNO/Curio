using System.Globalization;
using System.Text;
using Curio.Data.Tags;
using Microsoft.Data.Sqlite;
using Curio.Core.Search;
using SortKey = Curio.Core.Search.SortKey;

namespace Curio.Data.Search;

/// <summary>
/// Compiles a parsed search (<see cref="SearchNode"/>) and a view into the WHERE clause of a query on <c>files</c> (spec §11).
/// <para>
/// Safety: the SQL text is built only from constants and enum values. Every value that came from the query (a name, an
/// extension, a hash, a number, a time) is a bound parameter (<c>$p0</c>, <c>$p1</c>, …), never part of the text. A name
/// reaches FTS5 as one quoted FTS string (so <c>AND</c>, <c>NEAR</c>, <c>*</c> and <c>:</c> are plain characters), and
/// reaches <c>LIKE</c> with <c>%</c>, <c>_</c> and <c>\</c> escaped.
/// </para>
/// <para>
/// Every predicate is two-valued (it yields 1 or 0, never NULL), so <c>NOT</c> of it matches what it does not: a file with no
/// width is not "wider than 1000", and <c>-width:&gt;1000</c> finds it.
/// </para>
/// <para>
/// Tag, tag count and rating terms are compiled from a <see cref="SetPlan"/> (its <see cref="SetNode"/> leaves). Without one
/// they compile to <c>0</c>.
/// </para>
/// </summary>
internal static class SqlCompiler
{
    /// <summary>
    /// The view's filter exactly as the partial indexes of migration 0002 are declared. <paramref name="idDriven"/> writes
    /// <c>+status</c>: the unary plus keeps SQLite from using the status indexes for the term. Without statistics SQLite takes
    /// <c>status = ?</c> for a very selective constraint and walks the whole view in sort order, probing the hash for each row,
    /// where the hash index would find the few files at once.
    /// </summary>
    private static string ViewFilter(LibraryView view, bool idDriven)
    {
        var status = idDriven ? "+status" : "status";
        return view switch
        {
            LibraryView.Inbox => status + " = 'inbox'",
            LibraryView.All => status + " <> 'trashed'",
            LibraryView.Trash => status + " = 'trashed'",
            _ => throw new ArgumentOutOfRangeException(nameof(view), view, "Unknown library view."),
        };
    }

    /// <summary>True when every match must have a hash (a hash predicate alone or as an AND term): the hash index then drives the search.</summary>
    private static bool RequiresHash(SearchNode node) => node switch
    {
        PredicateNode { Predicate: HashPredicate } => true,
        AndNode and => and.Terms.Any(RequiresHash),
        _ => false,
    };

    /// <summary>
    /// True when every match comes from a list the query names (a hash, or a name, alone or as an AND term): SQLite then
    /// drives the search from that list and sorts the matches, whatever index the sort has.
    /// </summary>
    public static bool IsListDriven(SearchNode? query) => query switch
    {
        PredicateNode { Predicate: HashPredicate or NamePredicate } => true,
        AndNode and => and.Terms.Any(IsListDriven),
        _ => false,
    };

    /// <summary>
    /// The WHERE clause (without the keyword): the view's filter, then the query ANDed to it, and the parameters it uses.
    /// A null <paramref name="query"/> is the whole view.
    /// </summary>
    /// <param name="sort">
    /// The order the statement reads in, when it has one. A size term is then written <c>+size</c> unless the order is by size:
    /// without statistics SQLite takes <c>size &gt; ?</c> for selective, reads the size index and sorts every match, for each
    /// chunk again, where the sort's own index gives the first 512 at once.
    /// </param>
    /// <param name="sets">The terms of the query's <see cref="SetNode"/> leaves, by slot.</param>
    /// <param name="listSlot">
    /// The set (<see cref="SetPlan.ListSlot"/>) to write as a list of ids that drives the search; every other set is tested
    /// per row by <c>in_set</c> (<see cref="InSet"/>).
    /// </param>
    public static (string Where, IReadOnlyList<SqliteParameter> Parameters) Compile(SearchNode? query, LibraryView view, SortKey? sort = null,
        IReadOnlyList<SetTerm>? sets = null, int? listSlot = null)
    {
        // A list of ids, from hashes or from a set, is what SQLite must start from.
        var idDriven = listSlot is not null || (query is not null && RequiresHash(query));
        var writer = new Writer(idDriven, sizeMayDrive: listSlot is null && sort is null or SortKey.Size, sets ?? [], listSlot);
        writer.Sql.Append(ViewFilter(view, idDriven));
        if (query is not null)
        {
            writer.Sql.Append(" AND ");
            writer.Node(query);
        }

        return (writer.Sql.ToString(), writer.Parameters);
    }

    /// <summary>
    /// The sort key as SQL. The text is the same in the indexes of migration 0002 and in the statements
    /// (<see cref="SearchEngine"/>), or SQLite would not use the index. A file without the value sorts as -1: first when
    /// ascending, last when descending.
    /// </summary>
    public static string SortExpression(SortKey key) => key switch
    {
        SortKey.Imported => "imported_at",
        SortKey.Size => "size",
        SortKey.Resolution => "coalesce(width * height, -1)",
        SortKey.Duration => "coalesce(duration_ms, -1)",
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown sort key."),
    };

    /// <summary>The <c>files</c> column and the <c>known_hashes.algo</c> value of a hash algorithm. Both come from the enum, never from the query.</summary>
    internal static (string Column, string Algo) HashSource(HashAlgoFilter algo) => algo switch
    {
        HashAlgoFilter.Md5 => ("md5", "md5"),
        HashAlgoFilter.Sha256 => ("sha256", "sha256"),
        HashAlgoFilter.Pixel => ("pixel_hash", "pixel"),
        _ => throw new ArgumentOutOfRangeException(nameof(algo), algo, "Unknown hash algorithm."),
    };

    /// <summary>
    /// The ids of the files whose own hash column equals <paramref name="parameter"/>, each branch written so that SQLite
    /// seeks an index: <c>md5</c> has <c>ix_files_md5</c>; <c>sha256</c> has one partial index per storage (<c>store</c>,
    /// <c>linked</c>), which a query uses only when it names the storage by a constant; <c>pixel_hash</c> is nullable and has
    /// a partial index <c>WHERE pixel_hash IS NOT NULL</c>, which <c>= $p</c> alone does not prove (the parameter could be NULL)
    /// and <c>IS $p</c> never uses. Neither the column name nor the algorithm comes from the query.
    /// </summary>
    internal static string OwnHashIds(HashAlgoFilter algo, string parameter) => algo switch
    {
        HashAlgoFilter.Md5 => $"SELECT id FROM files WHERE md5 = {parameter}",
        HashAlgoFilter.Sha256 =>
            $"SELECT id FROM files WHERE sha256 = {parameter} AND storage = 'store' UNION SELECT id FROM files WHERE sha256 = {parameter} AND storage = 'linked'",
        HashAlgoFilter.Pixel => $"SELECT id FROM files WHERE pixel_hash IS NOT NULL AND pixel_hash = {parameter}",
        _ => throw new ArgumentOutOfRangeException(nameof(algo), algo, "Unknown hash algorithm."),
    };

    /// <summary><c>LIKE</c> treats <c>%</c>, <c>_</c> and the escape character itself as special; <c>ESCAPE '\'</c> makes them literal.</summary>
    internal static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    /// <summary>One FTS5 string literal: the text in double quotes, quotes inside doubled, so no FTS operator in it is live.</summary>
    internal static string QuoteFts(string text) => "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private sealed class Writer(bool idDriven, bool sizeMayDrive, IReadOnlyList<SetTerm> sets, int? listSlot)
    {
        public StringBuilder Sql { get; } = new();
        public List<SqliteParameter> Parameters { get; } = [];

        /// <summary>The status column; see <see cref="ViewFilter"/> for the plus.</summary>
        private string Status => idDriven ? "+status" : "status";

        private string Bind(object value)
        {
            var name = "$p" + Parameters.Count;
            Parameters.Add(new SqliteParameter(name, value));
            return name;
        }

        public void Node(SearchNode node)
        {
            switch (node)
            {
                case AndNode and: Group(and.Terms, " AND ", "1"); break;
                case OrNode or: Group(or.Terms, " OR ", "0"); break;
                case NotNode not:
                    Sql.Append("NOT (");
                    Node(not.Term);
                    Sql.Append(')');
                    break;
                case PredicateNode p: Predicate(p.Predicate); break;
                case SetNode set: Set(set.Slot); break;
                default: throw new ArgumentException($"Unknown search node {node.GetType().Name}.", nameof(node));
            }
        }

        private void Set(int slot)
        {
            var term = sets[slot];
            if (term.Set.Count == 0)
            {
                Sql.Append(term.Not ? '1' : '0');
            }
            else if (slot == listSlot)
            {
                var name = "$s" + slot.ToString(CultureInfo.InvariantCulture);
                Parameters.Add(new SqliteParameter(name, TagRows.Json(term.Set.ToArray().Select(id => (long)id))));
                Sql.Append("files.id IN (SELECT value FROM json_each(").Append(name).Append("))");
            }
            else
            {
                if (term.Not) Sql.Append("NOT ");
                Sql.Append("in_set(").Append(slot.ToString(CultureInfo.InvariantCulture)).Append(", files.id)");
            }
        }

        private void Group(IReadOnlyList<SearchNode> terms, string op, string whenEmpty)
        {
            if (terms.Count == 0)
            {
                Sql.Append(whenEmpty);
                return;
            }

            Sql.Append('(');
            for (var i = 0; i < terms.Count; i++)
            {
                if (i > 0) Sql.Append(op);
                Node(terms[i]);
            }

            Sql.Append(')');
        }

        private void Predicate(Predicate predicate)
        {
            switch (predicate)
            {
                case TypePredicate t: Type(t); break;
                case ComparePredicate c: Compare(c); break;
                case StatusPredicate s:
                    Sql.Append(s.Status switch
                    {
                        FileStatusFilter.Inbox => Status + " = 'inbox'",
                        FileStatusFilter.Archived => Status + " = 'archived'",
                        FileStatusFilter.Trashed => Status + " = 'trashed'",
                        _ => throw new ArgumentOutOfRangeException(nameof(predicate), s.Status, "Unknown status filter."),
                    });
                    break;
                case ImportedPredicate i: Imported(i); break;
                case HashPredicate h: Hash(h); break;
                case NamePredicate n: Name(n); break;
                // Only without a plan: a library whose tags nobody looked up finds no file by them.
                case TagPredicate or TagPatternPredicate or TagCountPredicate or RatingPredicate: Sql.Append('0'); break;
                // Until folders are searched (ts-uee.35).
                case FolderPredicate or FolderIdPredicate: Sql.Append('0'); break;
                default: throw new ArgumentException($"Unknown predicate {predicate.GetType().Name}.", nameof(predicate));
            }
        }

        private void Type(TypePredicate t)
        {
            switch (t.Filter)
            {
                // SVG is an image too; an animated image (frame_count > 1) is not a still.
                case TypeFilter.Image: Sql.Append("(mime LIKE 'image/%' AND coalesce(frame_count, 1) <= 1)"); break;
                case TypeFilter.Animation: Sql.Append("(mime LIKE 'image/%' AND coalesce(frame_count, 1) > 1)"); break;
                case TypeFilter.Video: Sql.Append("mime LIKE 'video/%'"); break;
                case TypeFilter.Format:
                    Sql.Append("ext = ").Append(Bind(t.Format ?? throw new ArgumentException("A format filter needs its format.", nameof(t))));
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(t), t.Filter, "Unknown type filter.");
            }
        }

        private void Compare(ComparePredicate c)
        {
            var (column, nullable) = c.Field switch
            {
                CompareField.Width => ("width", true),
                CompareField.Height => ("height", true),
                CompareField.SizeBytes => (sizeMayDrive ? "size" : "+size", false),
                CompareField.DurationMs => ("duration_ms", true),
                _ => throw new ArgumentOutOfRangeException(nameof(c), c.Field, "Unknown compare field."),
            };

            // `col IS NOT NULL AND …` keeps the predicate two-valued: a NULL column never matches, and NOT of it does.
            var guard = nullable ? column + " IS NOT NULL AND " : "";
            if (c.Op == CompareOp.Eq && c.Unit > 1)
            {
                // "rounds to": the half-open range around the value, half a unit each way (saturating at the long range).
                var half = c.Unit / 2;
                var low = c.Value < long.MinValue + half ? long.MinValue : c.Value - half;
                var high = c.Value > long.MaxValue - half ? long.MaxValue : c.Value + half;
                var lowName = Bind(low);
                var highName = Bind(high);
                Sql.Append('(').Append(guard).Append(column).Append(" >= ").Append(lowName)
                    .Append(" AND ").Append(column).Append(" < ").Append(highName).Append(')');
                return;
            }

            var op = c.Op switch
            {
                CompareOp.Eq => "=",
                CompareOp.Lt => "<",
                CompareOp.Gt => ">",
                CompareOp.Le => "<=",
                CompareOp.Ge => ">=",
                _ => throw new ArgumentOutOfRangeException(nameof(c), c.Op, "Unknown compare operator."),
            };
            var value = Bind(c.Value);
            if (nullable) Sql.Append('(').Append(guard).Append(column).Append(' ').Append(op).Append(' ').Append(value).Append(')');
            else Sql.Append(column).Append(' ').Append(op).Append(' ').Append(value);
        }

        private void Imported(ImportedPredicate i)
        {
            var hasFrom = i.FromMs != long.MinValue;
            var hasTo = i.ToMs != long.MaxValue;
            if (!hasFrom && !hasTo)
            {
                Sql.Append('1');
                return;
            }

            Sql.Append('(');
            if (hasFrom) Sql.Append("imported_at >= ").Append(Bind(i.FromMs));
            if (hasFrom && hasTo) Sql.Append(" AND ");
            if (hasTo) Sql.Append("imported_at < ").Append(Bind(i.ToMs));
            Sql.Append(')');
        }

        /// <summary>
        /// The file whose own column holds the hash, or the file a remembered row names: a kept or replaced file's older bytes
        /// still find it. <c>deleted</c> and <c>ignored</c> rows name no file and match nothing. It is one <c>files.id IN (…)</c>
        /// over the ids found by index (<see cref="OwnHashIds"/> and the <c>known_hashes</c> primary key), so it seeks in every
        /// view and keeps the predicate two-valued: the list holds no NULL (a purged row with no file is filtered out), so
        /// <c>NOT</c> of it matches every file that does not have the hash.
        /// </summary>
        private void Hash(HashPredicate h)
        {
            var (_, algo) = HashSource(h.Algo);
            var p = Bind(h.Hash);
            Sql.Append("files.id IN (").Append(OwnHashIds(h.Algo, p))
                .Append(" UNION SELECT CASE status WHEN 'replaced' THEN replaced_by_file_id ELSE file_id END FROM known_hashes WHERE algo = '")
                .Append(algo).Append("' AND hash = ").Append(p)
                .Append(" AND status IN ('in_library', 'same_pixels', 'replaced') AND CASE status WHEN 'replaced' THEN replaced_by_file_id ELSE file_id END IS NOT NULL)");
        }

        /// <summary>
        /// Any arrival name of the file contains the text, case-insensitively. Three characters or more use the trigram index.
        /// Shorter text has no trigram, so it scans <c>file_names</c> with <c>LIKE</c>. SQLite's <c>LIKE</c> folds ASCII case only
        /// while the trigram tokenizer folds Unicode case, so a name search of one or two non-ASCII letters is case-sensitive
        /// (accepted).
        /// </summary>
        private void Name(NamePredicate n)
        {
            // A file name cannot hold NUL, and SQLite reads a bound pattern as a C string (a NUL would cut it short).
            if (n.Text.Contains('\0', StringComparison.Ordinal))
            {
                Sql.Append('0');
                return;
            }

            if (CharacterCount(n.Text) >= 3)
            {
                Sql.Append("files.id IN (SELECT file_id FROM file_names WHERE id IN (SELECT rowid FROM file_names_fts WHERE file_names_fts MATCH ")
                    .Append(Bind(QuoteFts(n.Text))).Append("))");
                return;
            }

            Sql.Append("files.id IN (SELECT file_id FROM file_names WHERE name LIKE ").Append(Bind("%" + EscapeLike(n.Text) + "%")).Append(" ESCAPE '\\')");
        }

        /// <summary>Characters as the trigram tokenizer counts them: Unicode code points, not UTF-16 units.</summary>
        private static int CharacterCount(string text)
        {
            var count = 0;
            foreach (var _ in text.EnumerateRunes()) count++;
            return count;
        }
    }
}
