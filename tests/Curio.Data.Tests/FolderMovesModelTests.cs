using Curio.Core.Folders;
using Curio.Core.Undo;
using Curio.Data.Folders;
using Curio.Data.Sql;

namespace Curio.Data.Tests;

/// <summary>
/// Random renames, moves, undos, creations and deletions between the commits of two imports, against a model that only
/// watches where the folders are: for each place, the folders that left it, in order.
/// </summary>
public class FolderMovesModelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Names = ["a", "b", "c", "d"];

    private sealed class Import(FolderTarget target, int asked)
    {
        public FolderTarget Target { get; } = target;
        public int Asked { get; } = asked;
        public long? First { get; set; }          // where its first file went
        public bool Disturbed { get; set; }       // since it was asked, something that may rightly split it
    }

    private sealed class Model
    {
        private readonly Dictionary<long, (long Parent, string Key)> _last = [];   // where each folder was seen last
        private readonly List<(int Step, (long, string) Place, long Folder)> _left = [];
        private Dictionary<long, (long Parent, string Key)> _now = [];

        public void See(FolderLib lib, int step)
        {
            _now = lib.Query("SELECT id, ifnull(parent_id, 0), name_key FROM folders WHERE kind = 'manual'")
                .Select(l => l.Split(',')).ToDictionary(v => long.Parse(v[0]), v => (long.Parse(v[1]), v[2]));
            foreach (var (id, place) in _now)
            {
                if (_last.TryGetValue(id, out var before) && before != place) _left.Add((step, before, id));
                _last[id] = place;
            }
        }

        /// <summary>The folder an import asked at <paramref name="asked"/> puts its file into; null: a new one.</summary>
        public long? Find(int asked, IReadOnlyList<string> path, out bool moved)
        {
            moved = false;
            long at = 0;
            foreach (var key in path)
            {
                var left = _left.Where(e => e.Step > asked && e.Place == (at, key) && _now.ContainsKey(e.Folder)).Select(e => e.Folder).ToList();
                if (left.Count > 0)
                {
                    moved = true;
                    at = left[0];
                    continue;
                }

                var child = _now.Where(f => f.Value == (at, key)).Select(f => f.Key).ToList();
                if (child.Count == 0) return null;
                at = child[0];
            }

            return at;
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7, false)]
    [InlineData(8, false)]
    [InlineData(9, false)]
    public async Task Imports_end_where_the_model_says(int seed, bool deletes = true)
    {
        await using var lib = await FolderLib.NewAsync();
        var random = new Random(seed);
        var model = new Model();
        var files = lib.Files(200);
        var imports = new Import[2];
        var steps = new List<IUndoStep>();
        var (followed, committed, together) = (0, 0, 0);

        string[] Path() => [.. Enumerable.Range(0, random.Next(1, 4)).Select(_ => Names[random.Next(2)])];
        List<long> All() => [.. lib.Query("SELECT id FROM folders WHERE kind = 'manual' ORDER BY id").Select(long.Parse)];
        void Ask(int i, int step) => imports[i] = new Import(new FolderTarget(null, Path(), lib.Folders.Tree.Moves), step);

        Ask(0, 0);
        Ask(1, 0);
        for (var step = 1; step <= 200; step++)
        {
            var all = All();
            long? Any() => all.Count == 0 || random.Next(4) == 0 ? null : all[random.Next(all.Count)];
            var choice = random.Next(12);
            FolderChange? change = null;
            if (choice == 0)
            {
                var name = Names[random.Next(4)];
                change = await lib.Folders.CreateAsync(Any(), name, Ct);
                // A folder made by hand on the path can be where the import goes from then on.
                foreach (var one in imports) one.Disturbed |= one.Target.Path.Contains(name);
            }
            else if (choice <= 2 && Any() is { } renamed) change = await lib.Folders.RenameAsync(renamed, Names[random.Next(4)], Ct);
            else if (choice <= 4 && Any() is { } moved) change = await lib.Folders.MoveAsync(moved, Any(), random.Next(3), Ct);
            else if (choice == 5 && deletes && all.Count > 3 && Any() is { } deleted) change = await lib.Folders.DeleteAsync(deleted, Ct);
            else if (choice <= 7 && steps.Count > 0)
            {
                var back = random.Next(steps.Count);
                await steps[back].UndoAsync(null, Ct);
                steps.RemoveAt(back);
            }
            else if (choice == 8) Ask(random.Next(2), step);
            else if (choice > 8)
            {
                var import = imports[random.Next(2)];
                var (target, asked) = (import.Target, import.Asked);
                var expected = model.Find(asked, [.. target.Path.Select(FolderName.Key)], out var follows);
                var before = All();
                var file = files[committed++];
                var (shown, placed, again) = await lib.Db.Writer.RunAsync((c, tx) =>
                {
                    var shown = FolderRows.Resolve(c, tx, target);
                    var placed = FolderRows.Ensure(c, tx, target, 1, out _);
                    FolderRows.Append(c, tx, placed, file, 1);
                    return (shown, placed, FolderRows.Ensure(c, tx, shown, 1, out _));
                }, Ct);
                lib.Folders.Committed(true, false, [placed]);
                await lib.Folders.Reloading;

                if (expected is { } id) Assert.True(id == placed, $"seed {seed}, step {step}: {string.Join('/', target.Path)} went to {placed}, not {id}");
                else Assert.DoesNotContain(placed, before);
                Assert.Equal(placed, again);
                // Whatever the rule, renames and moves alone never split the files of one import.
                if (!import.Disturbed && import.First is { } first)
                {
                    Assert.True(first == placed, $"seed {seed}, step {step}: {string.Join('/', target.Path)} split between {first} and {placed}");
                    together++;
                }

                import.First ??= placed;
                if (follows) followed++;
                else Assert.Equal(target, shown);
            }

            if (change?.Undo is { } undo && (deletes || choice != 0)) steps.Add(undo);   // undoing a creation deletes
            // A deleted folder (also a creation undone) is made anew by its names.
            if (all.Except(All()).Any())
                foreach (var one in imports) one.Disturbed = true;
            model.See(lib, step);
        }

        lib.AssertSound();
        Assert.True(followed > 0, $"seed {seed} never followed a moved folder");
        // With deletions few imports stay undisturbed for two commits; without them the invariant must have been put to work.
        if (!deletes) Assert.True(together > 5, $"seed {seed} committed an undisturbed import twice only {together} times");
    }
}
