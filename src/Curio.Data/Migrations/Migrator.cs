using Microsoft.Data.Sqlite;
using Curio.Data.Sql;

namespace Curio.Data.Migrations;

public sealed class DatabaseTooNewException(int databaseVersion, int appVersion)
    : Exception($"The database is version {databaseVersion}; this app understands up to {appVersion}.")
{
    public int DatabaseVersion { get; } = databaseVersion;
    public int AppVersion { get; } = appVersion;
}

/// <summary>A database from before the first script: an early test version's, which nothing here can bring up to date.</summary>
public sealed class DatabaseTooOldException(int databaseVersion, int oldest)
    : Exception($"The database is version {databaseVersion}; this app understands {oldest} and later.")
{
    public int DatabaseVersion { get; } = databaseVersion;
    public int Oldest { get; } = oldest;
}

/// <summary>Applies embedded NNNN_name.sql scripts in order, one transaction each (spec §4).</summary>
public static class Migrator
{
    /// <summary>The newest schema version the embedded scripts under <paramref name="resourcePrefix"/> make.</summary>
    public static int Newest(string resourcePrefix) => Scripts(typeof(Migrator).Assembly, resourcePrefix).LastOrDefault().Version;

    /// <summary>The number of the first script under <paramref name="resourcePrefix"/>: no older database can be brought up.</summary>
    public static int Oldest(string resourcePrefix) => Scripts(typeof(Migrator).Assembly, resourcePrefix).FirstOrDefault().Version;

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
        var current = UserVersion(conn);
        if (current > appVersion) throw new DatabaseTooNewException(current, appVersion);

        if (scripts.Count > 0) RefuseTooOld(conn, current, scripts[0].Version);

        var pending = scripts.Where(s => s.Version > current).ToList();
        if (pending.Count == 0) return current;

        if (HasTables(conn)) beforeFirstMigration?.Invoke();

        foreach (var (name, version) in pending)
        {
            using var stream = asm.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.Cmd(reader.ReadToEnd(), tx)) cmd.ExecuteNonQuery();
            using (var cmd = conn.Cmd($"PRAGMA user_version = {version}", tx)) cmd.ExecuteNonQuery();
            tx.Commit();
            current = version;
        }

        return current;
    }

    /// <exception cref="DatabaseTooOldException">The database has tables and a version below <paramref name="oldest"/>.
    /// Version 0 is no early library's: it is a new database, or one that is not ours.</exception>
    public static void RefuseTooOld(SqliteConnection conn, int oldest) => RefuseTooOld(conn, UserVersion(conn), oldest);

    private static void RefuseTooOld(SqliteConnection conn, int current, int oldest)
    {
        if (current > 0 && current < oldest && HasTables(conn)) throw new DatabaseTooOldException(current, oldest);
    }

    private static int UserVersion(SqliteConnection conn)
    {
        using var cmd = conn.Cmd("PRAGMA user_version");
        return Convert.ToInt32((long)cmd.ExecuteScalar()!);
    }

    private static bool HasTables(SqliteConnection conn)
    {
        using var cmd = conn.Cmd("SELECT count(*) FROM sqlite_master WHERE type='table'");
        return (long)cmd.ExecuteScalar()! > 0;
    }
}
