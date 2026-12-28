using System.Security.Cryptography;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Data.Repositories;

namespace Curio.Data.Tests;

/// <summary>What the Trash tests share.</summary>
internal static class TrashTestHelpers
{
    public static Hash256 Sha(string path) => Hash256.FromBytes(SHA256.HashData(File.ReadAllBytes(path)));

    public static FileRow Row(PipelineFixture f, long id)
    {
        using var c = f.Session.Db.OpenReader();
        return FilesRepository.GetById(c, null, id)!;
    }

    public static string Stored(PipelineFixture f, FileRow r) => f.Session.Layout.StoredPath(r.Sha256, r.Ext);

    public static string Trashed(PipelineFixture f, FileRow r) => f.Session.Layout.TrashPath(r.Sha256, r.Ext);

    /// <summary>Runs <paramref name="action"/> once when the code passes <paramref name="point"/>, then lets it go on.</summary>
    public sealed class HookAt(string point, Action action) : ICrashPoints
    {
        private int _done;

        public void Hit(string p)
        {
            if (p == point && Interlocked.Exchange(ref _done, 1) == 0) action();
        }
    }
}
