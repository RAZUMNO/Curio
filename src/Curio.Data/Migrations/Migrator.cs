using Microsoft.Data.Sqlite;
using Curio.Data.Sql;

namespace Curio.Data.Migrations;

public sealed class DatabaseTooNewException(int databaseVersion, int appVersion)
    : Exception($"The database is version {databaseVersion}; this app understands up to {appVersion}.")
{
    public int DatabaseVersion { get; } = databaseVersion;
    public int AppVersion { get; } = appVersion;
}

/// <summary>Applies embedded NNNN_name.sql scripts in order, one transaction each (spec §4).</summary>
public static class Migrator
{
    /// <summary>Where a script stops for what SQL cannot do by itself (<see cref="Code"/>).</summary>
    private const string CodeMarker = "-- @code";

    // By script name; each runs in its script's transaction. Not SQL functions: those are native callbacks under NativeAOT.
    private static readonly Dictionary<string, Action<SqliteConnection, SqliteTransaction>> Code = new(StringComparer.Ordinal)
    {
        ["Curio.Data.Migrations.Library.0007_tag_sort_key.sql"] = TagSortKeys.Fill,
    };

    /// <summary>The newest schema version the embedded scripts under <paramref name="resourcePrefix"/> make.</summary>
    public static int Newest(string resourcePrefix) => Scripts(typeof(Migrator).Assembly, resourcePrefix).LastOrDefault().Version;

    private static List<(string Name, int Version)> Scripts(System.Reflection.Assembly asm, string resourcePrefix) =>
    [
        .. asm.GetManifestResourceNames()
            .Where(n => n.StartsWith(resourcePrefix, StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
            .Select(n => (Name: n, Version: int.Parse(n.AsSpan(resourcePrefix.Length, 4))))
            .OrderBy(s => s.Version),
    ];

    public static int Migrate(SqliteConnection conn, string resourcePrefix, Action? beforeFirstMigration)
        => Migrate(conn, typeof(Migrator).Assembly, resourcePrefix, beforeFirstMigration);

    public static int Migrate(SqliteConnection conn, System.Reflection.Assembly asm, string resourcePrefix, Action? beforeFirstMigration)
    {
        var scripts = Scripts(asm, resourcePrefix);
        var duplicate = scripts.GroupBy(s => s.Version).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new InvalidOperationException($"Duplicate migration version {duplicate.Key:D4} under '{resourcePrefix}'.");
        var appVersion = scripts.Count == 0 ? 0 : scripts[^1].Version;
        int current;
        using (var cmd = conn.Cmd("PRAGMA user_version")) current = Convert.ToInt32((long)cmd.ExecuteScalar()!);
        if (current > appVersion) throw new DatabaseTooNewException(current, appVersion);

        var pending = scripts.Where(s => s.Version > current).ToList();
        if (pending.Count == 0) return current;

        bool hasTables;
        using (var cmd = conn.Cmd("SELECT count(*) FROM sqlite_master WHERE type='table'")) hasTables = (long)cmd.ExecuteScalar()! > 0;
        if (hasTables) beforeFirstMigration?.Invoke();

        foreach (var (name, version) in pending)
        {
            using var stream = asm.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            var sql = reader.ReadToEnd();
            using var tx = conn.BeginTransaction();
            if (Code.TryGetValue(name, out var code))
            {
                var parts = sql.Split(CodeMarker, 2);
                using (var cmd = conn.Cmd(parts[0], tx)) cmd.ExecuteNonQuery();
                code(conn, tx);
                using (var cmd = conn.Cmd(parts[1], tx)) cmd.ExecuteNonQuery();
            }
            else
            {
                using var cmd = conn.Cmd(sql, tx);
                cmd.ExecuteNonQuery();
            }

            using (var cmd = conn.Cmd($"PRAGMA user_version = {version}", tx)) cmd.ExecuteNonQuery();
            tx.Commit();
            current = version;
        }

        return current;
    }
}
