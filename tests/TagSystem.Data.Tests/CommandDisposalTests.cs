using System.Text.RegularExpressions;

namespace TagSystem.Data.Tests;

/// <summary>
/// Every SQLite command is disposed (<see cref="Sql.SqlHelpers.Cmd"/>). A command left to the garbage collector keeps its
/// statement until the finalizer thread gets to it, and a connection closed before that stays open, holding
/// <c>library.db</c>: Windows CI failed so, now and then, deleting a test library (ts-ahp.5). Whether a collection lands
/// in that window is luck, so this checks the cause instead. A command made with <c>Cmd(...)</c> or <c>CreateCommand()</c>
/// (after any <c>.P(...)</c> calls) must be bound by <c>using</c>, passed straight into a helper that disposes it
/// (<see cref="WrappingDisposers"/>, <see cref="ChainedDisposers"/>), or returned (also from a <c>var</c> that the block
/// returns). Comments and string literals are skipped. <see cref="TempDirTests"/> shows the window itself.
/// </summary>
public partial class CommandDisposalTests
{
    /// <summary>Take a command as their argument and dispose it: <c>Many(c.Cmd(...))</c> (FilesRepository), <c>Read(c.Cmd(...))</c> (ImportReviewRepository).</summary>
    private static readonly string[] WrappingDisposers = ["Many", "Read"];

    /// <summary>Called on a command and dispose it: <c>c.Cmd(...).RunScalar()</c> (<see cref="CommandRuns"/>, tests).</summary>
    private static readonly string[] ChainedDisposers = ["RunNonQuery", "RunScalar"];

    /// <summary>A command made on a line with this text is not checked (a test that needs one left to the finalizer).</summary>
    private const string OnPurpose = "leaked on purpose";

    [Fact]
    public void Every_command_is_disposed()
    {
        var root = RepoRoot();
        var found = SourceFiles(root)
            .SelectMany(f => UndisposedCommands(File.ReadAllText(f)).Select(line => $"{Path.GetRelativePath(root, f)}:{line}"))
            .ToList();
        Assert.True(found.Count == 0,
            $"Commands not disposed (bind them with using, pass them to a helper that disposes them, or return them):\n{string.Join("\n", found)}");
    }

    /// <summary>Each helper the lint trusts disposes the command it is given, first thing; so does every other method of that name that takes one.</summary>
    [Fact]
    public void Every_helper_the_lint_trusts_disposes_its_command()
    {
        var code = string.Join("\n", SourceFiles(RepoRoot()).Select(f => CodeOnly(File.ReadAllText(f))));
        Assert.All(WrappingDisposers.Concat(ChainedDisposers), name =>
        {
            var definitions = Regex.Matches(code, $@"\b{name}\((?:this\s+)?SqliteCommand\s+(\w+)\)\s*\{{\s*(using\s*\(\s*\1\s*\))?");
            Assert.NotEmpty(definitions);
            Assert.All(definitions, d => Assert.True(d.Groups[2].Success, $"{name} does not dispose its command first: {d.Value}"));
        });
    }

    [Theory]
    [InlineData("var n = (long)c.Cmd(\"SELECT count(*) FROM t\").ExecuteScalar()!;")]
    [InlineData("c.Cmd(\"UPDATE t SET a=$a WHERE (b) IN (1, 2)\", tx).P(\"$a\", F(1)).P(\"$b\", ')').ExecuteNonQuery();")]
    [InlineData("using var r = c.Cmd(\"\"\"\n    SELECT x FROM t WHERE y IN ('(')\n    \"\"\").ExecuteReader();")]
    [InlineData("c.Cmd($\"PRAGMA user_version = {version}\", tx)\n    .P(\"$a\", 1)\n    .ExecuteNonQuery();")]
    [InlineData("c.Cmd(@\"SELECT \"\")\"\"\").ExecuteNonQuery();")]
    [InlineData("var cmd = c.Cmd(\"UPDATE t SET a=$a\", tx).P(\"$a\", 1);\ncmd.ExecuteNonQuery();")]
    [InlineData("var cmd = c.Cmd(\"SELECT 1\");\nreturn cmd.ExecuteScalar();")]
    [InlineData("var cmd = c.CreateCommand();\ncmd.CommandText = \"DELETE FROM t\";\ncmd.ExecuteNonQuery();")]
    [InlineData("c.CreateCommand().ExecuteNonQuery();")]
    [InlineData("Use(c.Cmd(\"SELECT 1\"));")]
    [InlineData("_cmd = c.Cmd(\"SELECT 1\");")]
    [InlineData("await db.Writer.RunAsync((c, tx) => c.Cmd(\"DELETE FROM t\", tx), ct);")]
    public void Lint_flags_a_command_that_is_not_disposed(string code) => Assert.Single(UndisposedCommands(code));

    /// <summary>
    /// The re-review's mutation (ts-ahp.5): <c>FilesRepository.SetStatus</c> without its <c>using</c>. The whole Data suite
    /// passed so; the lint must not.
    /// </summary>
    [Fact]
    public void Lint_flags_SetStatus_without_its_using()
    {
        const string mutated = """
            public static void SetStatus(SqliteConnection c, SqliteTransaction? tx, long id, string status, string? restoreStatus, long? trashedAt, long nowMs)
            {
                var cmd = c.Cmd("UPDATE files SET status=$s, restore_status=$r, trashed_at=$t, modified_at=$now WHERE id=$id", tx)
                    .P("$s", status).P("$r", restoreStatus).P("$t", trashedAt).P("$now", nowMs).P("$id", id);
                cmd.ExecuteNonQuery();
            }
            """;
        Assert.Equal([3], UndisposedCommands(mutated));
    }

    [Theory]
    [InlineData("using var cmd = c.Cmd(\"SELECT ')' \", tx).P(\"$a\", 1);\ncmd.ExecuteNonQuery();")]
    [InlineData("using (var cmd = c.Cmd(\"SELECT \\\")\\\"\")) n = cmd.ExecuteNonQuery();")]
    [InlineData("using var cmd = c.CreateCommand();\ncmd.CommandText = \"DELETE FROM t\";\ncmd.ExecuteNonQuery();")]
    [InlineData("return Many(c.Cmd($\"SELECT {Columns} FROM files WHERE id=$id\", tx).P(\"$id\", id)).FirstOrDefault();")]
    [InlineData("public static IReadOnlyList<ReviewItem> List(SqliteConnection c) => Read(c.Cmd($\"SELECT {Columns} FROM import_review\"));")]
    [InlineData("Assert.Equal(1L, (long)c.Cmd(\"PRAGMA foreign_keys\").RunScalar()!);")]
    [InlineData("c.Cmd(\"DELETE FROM t\", tx)\n    .P(\"$a\", 1)\n    .RunNonQuery();")]
    [InlineData("return c.Cmd(\"SELECT 1\", tx).P(\"$a\", 1);")]
    [InlineData("static SqliteCommand Make(SqliteConnection c) => c.Cmd(\"SELECT 1\");")]
    [InlineData("{\n    var cmd = c.CreateCommand();\n    cmd.CommandText = sql;\n    return cmd;\n}")]
    [InlineData("/// <c>c.Cmd(\"x\").ExecuteScalar()</c> leaves the command undisposed\nint x; /* c.Cmd(\"y\").ExecuteNonQuery() */")]
    [InlineData("var s = \"c.Cmd(x).ExecuteNonQuery()\" + @\"c.Cmd(\"\"y\"\").ExecuteNonQuery()\" + $\"{(a ? \"c.Cmd(\" : \"\")}\" + '\"';")]
    [InlineData("var cmd = c.Cmd(\"SELECT 1\");   // leaked on purpose: this test needs a command for the finalizer")]
    public void Lint_allows_a_command_that_is_disposed(string code) => Assert.Empty(UndisposedCommands(code));

    /// <summary>The line of each command made with <c>.Cmd(</c> or <c>.CreateCommand(</c> that is not disposed (see the class remarks).</summary>
    private static List<int> UndisposedCommands(string source)
    {
        var code = CodeOnly(source);
        var lines = source.Split('\n');
        var found = new List<int>();
        foreach (var made in new[] { ".Cmd(", ".CreateCommand(" })
        {
            for (var at = code.IndexOf(made, StringComparison.Ordinal); at >= 0; at = code.IndexOf(made, at + 1, StringComparison.Ordinal))
            {
                var line = 1 + code.AsSpan(0, at).Count('\n');
                if (!lines[line - 1].Contains(OnPurpose, StringComparison.Ordinal) && !Disposed(code, at, at + made.Length - 1)) found.Add(line);
            }
        }

        found.Sort();
        return found;
    }

    // code[dot] is the '.' before Cmd or CreateCommand, code[open] its '('.
    private static bool Disposed(string code, int dot, int open)
    {
        var next = SkipSpace(code, AfterParens(code, open));
        while (At(code, next, ".P(")) next = SkipSpace(code, AfterParens(code, next + 2));
        if (At(code, next, ".")) return ChainedDisposers.Any(d => At(code, next, $".{d}("));

        var start = dot;
        while (start > 0 && (char.IsLetterOrDigit(code[start - 1]) || code[start - 1] is '_' or '.')) start--;   // the connection
        var before = code[Math.Max(0, start - 200)..start].TrimEnd();
        var end = next < code.Length ? code[next] : ';';
        if (UsingDeclaration().IsMatch(before)) return true;
        if (end == ';' && Returned().IsMatch(before)) return true;
        if (end == ')' && WrappingDisposers.Any(d => before.EndsWith($"{d}(", StringComparison.Ordinal) && (before.Length == d.Length + 1 || !IsWordChar(before[^(d.Length + 2)])))) return true;
        return end == ';' && VarDeclaration().Match(before) is { Success: true } v && DisposedInBlock(code, next, v.Groups[1].Value);
    }

    // The variable is returned or bound by using(...) before the block that declares it ends.
    private static bool DisposedInBlock(string code, int from, string name)
    {
        var depth = 0;
        var to = from;
        for (; to < code.Length; to++)
        {
            if (code[to] == '{') depth++;
            else if (code[to] == '}' && depth-- == 0) break;
        }

        return Regex.IsMatch(code[from..to], $@"\breturn\s+{name}\s*;|\busing\s*\(\s*{name}\s*\)");
    }

    [GeneratedRegex(@"\busing\s*\(?\s*\w+\s+\w+\s*=$")]
    private static partial Regex UsingDeclaration();

    [GeneratedRegex(@"(?:\breturn|=>)$")]
    private static partial Regex Returned();

    [GeneratedRegex(@"\bvar\s+(\w+)\s*=$")]
    private static partial Regex VarDeclaration();

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static bool At(string code, int i, string text) => string.CompareOrdinal(code, i, text, 0, text.Length) == 0;

    private static int SkipSpace(string code, int i)
    {
        while (i < code.Length && char.IsWhiteSpace(code[i])) i++;
        return i;
    }

    // code[open] is '(' in code without literals or comments: the index after its matching ')'.
    private static int AfterParens(string code, int open)
    {
        var depth = 0;
        for (var i = open; i < code.Length; i++)
        {
            if (code[i] == '(') depth++;
            else if (code[i] == ')' && --depth == 0) return i + 1;
        }

        return code.Length;
    }

    /// <summary><paramref name="source"/> with comments and string and char literals blanked (newlines kept), so only code is matched.</summary>
    private static string CodeOnly(string source)
    {
        var code = source.ToCharArray();
        for (var i = 0; i < source.Length;)
        {
            var end = LiteralOrCommentEnd(source, i);
            if (end == i)
            {
                i++;
                continue;
            }

            for (var k = i; k < end; k++)
            {
                if (code[k] != '\n') code[k] = ' ';
            }

            i = end;
        }

        return new string(code);
    }

    // The index after the comment or string or char literal that starts at code[i]; i when none does.
    private static int LiteralOrCommentEnd(string code, int i)
    {
        if (At(code, i, "//"))
        {
            var newline = code.IndexOf('\n', i);
            return newline < 0 ? code.Length : newline;
        }

        if (At(code, i, "/*"))
        {
            var close = code.IndexOf("*/", i + 2, StringComparison.Ordinal);
            return close < 0 ? code.Length : close + 2;
        }

        if (code[i] == '\'')
        {
            var close = code.IndexOf('\'', i + (At(code, i + 1, "\\") ? 3 : 2));   // 'x', '\x', '\u0041'
            return close < 0 ? code.Length : close + 1;
        }

        var j = i;
        bool interpolated = false, verbatim = false;
        for (; j < code.Length && code[j] is '$' or '@'; j++)
        {
            if (code[j] == '$') interpolated = true;
            else verbatim = true;
        }

        if (j >= code.Length || code[j] != '"') return i;
        var quotes = 0;
        while (j + quotes < code.Length && code[j + quotes] == '"') quotes++;
        if (!verbatim && quotes >= 3)
        {
            var close = code.IndexOf(new string('"', quotes), j + quotes, StringComparison.Ordinal);   // raw: holes ignored
            return close < 0 ? code.Length : close + quotes;
        }

        for (var k = j + 1; k < code.Length; k++)
        {
            if (!verbatim && code[k] == '\\') k++;
            else if (code[k] == '"')
            {
                if (verbatim && At(code, k + 1, "\"")) k++;
                else return k + 1;
            }
            else if (interpolated && code[k] == '{')
            {
                if (At(code, k + 1, "{")) k++;
                else k = HoleEnd(code, k) - 1;
            }
        }

        return code.Length;
    }

    // code[open] is the '{' of an interpolation hole: the index after its '}', skipping literals inside it.
    private static int HoleEnd(string code, int open)
    {
        var depth = 0;
        for (var k = open; k < code.Length;)
        {
            var end = LiteralOrCommentEnd(code, k);
            if (end > k)
            {
                k = end;
                continue;
            }

            if (code[k] == '{') depth++;
            else if (code[k] == '}' && --depth == 0) return k + 1;
            k++;
        }

        return code.Length;
    }

    private static IEnumerable<string> SourceFiles(string root) =>
        new[] { Path.Combine(root, "src", "TagSystem.Data"), Path.Combine(root, "tests", "TagSystem.Data.Tests") }
            .SelectMany(dir => Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
                .Where(f => Path.GetRelativePath(dir, f).Split(Path.DirectorySeparatorChar)[..^1].All(d => d is not ("bin" or "obj"))));

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TagSystem.slnx"))) return dir.FullName;
        }

        throw new InvalidOperationException($"TagSystem.slnx not found above {AppContext.BaseDirectory}");
    }
}
