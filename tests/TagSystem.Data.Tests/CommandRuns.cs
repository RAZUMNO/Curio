using Microsoft.Data.Sqlite;

namespace TagSystem.Data.Tests;

/// <summary>One-off test SQL that disposes its command (see <see cref="Sql.SqlHelpers.Cmd"/> and <see cref="CommandDisposalTests"/>).</summary>
public static class CommandRuns
{
    /// <summary><see cref="SqliteCommand.ExecuteNonQuery"/>, then disposes <paramref name="cmd"/>.</summary>
    public static int RunNonQuery(this SqliteCommand cmd)
    {
        using (cmd) return cmd.ExecuteNonQuery();
    }

    /// <summary><see cref="SqliteCommand.ExecuteScalar"/>, then disposes <paramref name="cmd"/>.</summary>
    public static object? RunScalar(this SqliteCommand cmd)
    {
        using (cmd) return cmd.ExecuteScalar();
    }
}
