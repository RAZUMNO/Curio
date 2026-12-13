namespace TagSystem.Data.Tests;

/// <summary>
/// Every SQLite command is disposed (<see cref="Sql.SqlHelpers.Cmd"/>). A command left to the garbage collector keeps its
/// statement until the finalizer thread gets to it, and a connection closed before that stays open, holding
/// <c>library.db</c>: Windows CI failed so, now and then, deleting a test library (ts-ahp.5). Whether a collection lands
/// in that window is luck, so this checks the cause instead: a command made with <c>Cmd(...)</c> and executed in the same
/// expression (after any <c>.P(...)</c>) is never disposed. <see cref="TempDirTests"/> shows the window itself.
/// </summary>
public class CommandDisposalTests
{
    [Fact]
    public void No_command_is_executed_where_it_is_made()
    {
        var root = RepoRoot();
        var found = new[] { Path.Combine(root, "src", "TagSystem.Data"), Path.Combine(root, "tests", "TagSystem.Data.Tests") }
            .SelectMany(dir => Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
                .Where(f => Path.GetRelativePath(dir, f).Split(Path.DirectorySeparatorChar)[..^1].All(d => d is not ("bin" or "obj"))))
            .Where(f => Path.GetFileName(f) != $"{nameof(CommandDisposalTests)}.cs")   // its own samples
            .SelectMany(f => InlineExecutions(File.ReadAllText(f)).Select(line => $"{Path.GetRelativePath(root, f)}:{line}"))
            .ToList();
        Assert.True(found.Count == 0, $"Commands executed where they are made, so never disposed:\n{string.Join("\n", found)}");
    }

    [Theory]
    [InlineData("var n = (long)c.Cmd(\"SELECT count(*) FROM t\").ExecuteScalar()!;")]
    [InlineData("c.Cmd(\"UPDATE t SET a=$a WHERE (b) IN (1, 2)\", tx).P(\"$a\", F(1)).P(\"$b\", ')').ExecuteNonQuery();")]
    [InlineData("using var r = c.Cmd(\"\"\"\n    SELECT x FROM t WHERE y IN ('(')\n    \"\"\").ExecuteReader();")]
    [InlineData("c.Cmd($\"PRAGMA user_version = {version}\", tx)\n    .P(\"$a\", 1)\n    .ExecuteNonQuery();")]
    [InlineData("c.Cmd(@\"SELECT \"\")\"\"\").ExecuteNonQuery();")]
    public void Lint_flags_a_command_executed_where_it_is_made(string code) => Assert.Single(InlineExecutions(code));

    [Theory]
    [InlineData("using var cmd = c.Cmd(\"SELECT ')' \", tx).P(\"$a\", 1);\ncmd.ExecuteNonQuery();")]
    [InlineData("using (var cmd = c.Cmd(\"SELECT \\\")\\\"\")) n = cmd.ExecuteNonQuery();")]
    [InlineData("return Many(c.Cmd($\"SELECT {Columns} FROM files WHERE id=$id\", tx).P(\"$id\", id)).FirstOrDefault();")]
    public void Lint_allows_a_command_that_is_disposed(string code) => Assert.Empty(InlineExecutions(code));

    /// <summary>The line of each <c>.Cmd(...)</c> that, after any <c>.P(...)</c> calls, goes straight on to <c>.Execute…</c>.</summary>
    private static IEnumerable<int> InlineExecutions(string code)
    {
        for (var at = code.IndexOf(".Cmd(", StringComparison.Ordinal); at >= 0; at = code.IndexOf(".Cmd(", at + 1, StringComparison.Ordinal))
        {
            var next = SkipSpace(code, AfterParens(code, at + 4));
            while (string.CompareOrdinal(code, next, ".P(", 0, 3) == 0) next = SkipSpace(code, AfterParens(code, next + 2));
            if (string.CompareOrdinal(code, next, ".Execute", 0, 8) == 0) yield return 1 + code.AsSpan(0, at).Count('\n');
        }
    }

    private static int SkipSpace(string code, int i)
    {
        while (i < code.Length && char.IsWhiteSpace(code[i])) i++;
        return i;
    }

    // code[open] is '(': the index after its matching ')', skipping string and char literals.
    private static int AfterParens(string code, int open)
    {
        var depth = 0;
        for (var i = open; i < code.Length; i++)
        {
            switch (code[i])
            {
                case '"':
                    i = AfterString(code, i) - 1;
                    break;
                case '\'':
                    i += code[i + 1] == '\\' ? 3 : 2;   // 'x' or '\x'
                    break;
                case '(':
                    depth++;
                    break;
                case ')' when --depth == 0:
                    return i + 1;
            }
        }

        return code.Length;
    }

    // code[i] is '"': the index after its string literal (regular, verbatim or raw; not an interpolation hole that holds quotes).
    private static int AfterString(string code, int i)
    {
        if (string.CompareOrdinal(code, i, "\"\"\"", 0, 3) == 0)
        {
            var close = code.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
            return close < 0 ? code.Length : close + 3;
        }

        var verbatim = (i > 0 && code[i - 1] == '@') || (i > 1 && code[i - 2] == '@');
        for (var j = i + 1; j < code.Length; j++)
        {
            if (!verbatim && code[j] == '\\') j++;
            else if (code[j] == '"')
            {
                if (verbatim && j + 1 < code.Length && code[j + 1] == '"') j++;
                else return j + 1;
            }
        }

        return code.Length;
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TagSystem.slnx"))) return dir.FullName;
        }

        throw new InvalidOperationException($"TagSystem.slnx not found above {AppContext.BaseDirectory}");
    }
}
