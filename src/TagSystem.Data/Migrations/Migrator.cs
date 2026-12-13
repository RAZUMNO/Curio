using Microsoft.Data.Sqlite;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Migrations;

public sealed class DatabaseTooNewException(int databaseVersion, int appVersion)
    : Exception($"The database is version {databaseVersion}; this app understands up to {appVersion}.")
{
    public int DatabaseVersion { get; } = databaseVersion;
    public int AppVersion { get; } = appVersion;
}

/// <summary>Applies embedded NNNN_name.sql scripts in order, one transaction each (spec §4).</summary>
public static class Migrator
{
    public static int Migrate(SqliteConnection conn, string resourcePrefix, Action? beforeFirstMigration)
        => Migrate(conn, typeof(Migrator).Assembly, resourcePrefix, beforeFirstMigration);

    public static int Migrate(SqliteConnection conn, System.Reflection.Assembly asm, string resourcePrefix, Action? beforeFirstMigration)
    {
        var scripts = asm.GetManifestResourceNames()
            .Where(n => n.StartsWith(resourcePrefix, StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
            .Select(n => (Name: n, Version: int.Parse(n.AsSpan(resourcePrefix.Length, 4))))
            .OrderBy(s => s.Version)
            .ToList();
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
            using (var cmd = conn.Cmd(sql, tx)) cmd.ExecuteNonQuery();
            using (var cmd = conn.Cmd($"PRAGMA user_version = {version}", tx)) cmd.ExecuteNonQuery();
            tx.Commit();
            current = version;
        }

        return current;
    }
}
