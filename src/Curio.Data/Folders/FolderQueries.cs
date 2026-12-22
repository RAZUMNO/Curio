using Curio.Data.Sql;
using Curio.Data.Tags;

namespace Curio.Data.Folders;

/// <param name="Memberships">Rows: a file in two of the folders counts twice.</param>
/// <param name="Files">Different files, those in the Trash included.</param>
public sealed record FolderContent(long Memberships, int Files);

/// <summary>Reads of the folders for the app. Safe off the UI thread.</summary>
public static class FolderQueries
{
    /// <summary>What these folders hold.</summary>
    public static Task<FolderContent> ContentAsync(SqliteDatabase db, IReadOnlyCollection<long> folders, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(folders);
        return Task.Run(() =>
        {
            using var c = db.OpenReader();
            using var tx = c.BeginTransaction(deferred: true);
            using var cmd = c.Cmd("""
                SELECT count(*), count(DISTINCT file_id) FROM folder_files
                 WHERE folder_id IN (SELECT value FROM json_each($folders))
                """, tx).P("$folders", TagRows.Json(folders));
            using var r = cmd.ExecuteReader();
            r.Read();
            return new FolderContent(r.GetInt64(0), r.GetInt32(1));
        }, ct);
    }
}
