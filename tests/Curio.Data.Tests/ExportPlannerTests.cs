using Curio.Core.Export;
using Curio.Core.Jobs;
using Curio.Core.Tags;
using Curio.Data.Export;
using Curio.Data.Sql;
using Curio.Data.Tags;
using System.Text.Json;

namespace Curio.Data.Tests;

public class ExportPlannerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("plus2", TimeSpan.FromHours(2), "plus2", "plus2");

    private sealed class Lib : IAsyncDisposable
    {
        public required FolderLib Folders { get; init; }
        public required TagService Tags { get; init; }
        public required ExportPlanner Planner { get; init; }
        public SqliteDatabase Db => Folders.Db;

        public static async Task<Lib> NewAsync(Action<SqliteDatabase>? seed = null)
        {
            var folders = await FolderLib.NewAsync();
            seed?.Invoke(folders.Db);
            var tags = await TagService.OpenAsync(folders.Db, folders.Index, folders.Clock);
            return new Lib { Folders = folders, Tags = tags, Planner = new ExportPlanner(folders.Db, tags, folders.Folders, Zone) };
        }

        public long File(string? name, string ext = "jpg", long size = 10, long imported = 0) => SearchSeed.Insert(Db, f =>
        {
            if (name is not null) f.Names.Add(name);
            f.Ext = ext;
            f.Size = size;
            f.ImportedAt = imported;
        });

        /// <summary>Plans a new job and returns its rows as "file path", with " done detail" for those that have an outcome.</summary>
        public async Task<List<string>> PlanAsync(ExportRequest request)
        {
            var job = Job();
            await Planner.PlanAsync(job, request, Ct);
            return Rows(job);
        }

        public long Job()
        {
            Folders.Execute("INSERT INTO jobs(type, payload, state, created_at, updated_at) VALUES ('export', '{}', 'queued', 0, 0)");
            return long.Parse(Folders.Query("SELECT max(id) FROM jobs")[0]);
        }

        public List<string> Rows(long job) => Folders.Query($"""
            SELECT file_id || ' ' || rel_path || ifnull(' ' || done, '') || ifnull(' ' || detail, '')
              FROM export_items WHERE job_id = {job} ORDER BY seq
            """);

        public async ValueTask DisposeAsync()
        {
            await Tags.DisposeAsync();
            await Folders.DisposeAsync();
        }
    }

    private static ExportRequest Selection(IReadOnlyList<long> files, string pattern = "{name}", bool text = false) =>
        new("/out", files, null, false, pattern, text);

    private static ExportRequest Folder(long folder, bool subfolders, string pattern = "{number} {name}", bool text = false) =>
        new("/out", null, folder, subfolders, pattern, text);

    [Fact]
    public async Task Selection_in_the_given_order()
    {
        await using var lib = await Lib.NewAsync();
        var files = Enumerable.Range(0, 12).Select(i => lib.File($"f{i}.png")).ToArray();
        long[] order = [files[2], files[0], files[1], files[0], .. files[3..]];

        var rows = await lib.PlanAsync(Selection(order, "{number}-{name}"));

        Assert.Equal(12, rows.Count);
        Assert.Equal([$"{files[2]} 01-f2.jpg", $"{files[0]} 02-f0.jpg", $"{files[1]} 03-f1.jpg", $"{files[3]} 04-f3.jpg"], rows[..4]);
        Assert.Equal($"{files[11]} 12-f11.jpg", rows[^1]);
    }

    [Fact]
    public async Task Folder_with_and_without_subfolders()
    {
        await using var lib = await Lib.NewAsync();
        var a = await lib.Folders.Create("A");
        var b = await lib.Folders.Create("B: b", a);
        var c = await lib.Folders.Create("C", b);
        await lib.Folders.Create("Empty", a);
        var other = await lib.Folders.Create("Other");
        var files = Enumerable.Range(0, 13).Select(i => lib.File($"f{i}.png")).ToArray();
        FolderSeed.Put(lib.Db, a, files[1], files[0]);
        FolderSeed.Put(lib.Db, c, files[2..]);
        FolderSeed.Put(lib.Db, other, files[0]);

        var alone = await lib.PlanAsync(Folder(a, false));
        var all = await lib.PlanAsync(Folder(a, true));

        Assert.Equal([$"{files[1]} 1 f1.jpg", $"{files[0]} 2 f0.jpg"], alone);
        Assert.Equal(13, all.Count);
        // Folders with no file of their own appear only on the way down; the width fits the largest folder, 11.
        Assert.Equal([$"{files[1]} 01 f1.jpg", $"{files[0]} 02 f0.jpg", $"{files[2]} B_ b/C/01 f2.jpg"], all[..3]);
        Assert.Equal($"{files[12]} B_ b/C/11 f12.jpg", all[^1]);
        Assert.DoesNotContain(all, r => r.Contains("Empty", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_file_in_two_subfolders_goes_to_both()
    {
        await using var lib = await Lib.NewAsync();
        var a = await lib.Folders.Create("A");
        var x = await lib.Folders.Create("x", a);
        var y = await lib.Folders.Create("y", a);
        var f = lib.File("f.png", size: 7);
        FolderSeed.Put(lib.Db, x, f);
        FolderSeed.Put(lib.Db, y, f);

        var rows = await lib.PlanAsync(Folder(a, true, "{name}"));
        var preview = await lib.Planner.PreviewAsync(Folder(a, true, "{name}"), 5, Ct);

        Assert.Equal([$"{f} x/f.jpg", $"{f} y/f.jpg"], rows);
        Assert.Equal((2, 14L), (preview.Files, preview.Bytes));
    }

    [Fact]
    public async Task Same_names_are_numbered()
    {
        await using var lib = await Lib.NewAsync();
        var f1 = lib.File("Cat.png");
        var f2 = lib.File("cat.png");
        var f3 = lib.File("cat (2).png");
        var f4 = lib.File("CAT.png");
        var composed = lib.File("\u00E9.png");
        var decomposed = lib.File("e\u0301.png");

        var rows = await lib.PlanAsync(Selection([f1, f2, f3, f4, composed, decomposed]));

        Assert.Equal(
            [$"{f1} Cat.jpg", $"{f2} cat (2).jpg", $"{f3} cat (2) (2).jpg", $"{f4} CAT (3).jpg", $"{composed} \u00E9.jpg",
                $"{decomposed} e\u0301 (2).jpg"],
            rows);
    }

    [Fact]
    public async Task A_folder_name_is_never_a_file_name()
    {
        await using var lib = await Lib.NewAsync();
        var a = await lib.Folders.Create("A");
        var sub = await lib.Folders.Create("x.jpg", a);
        var f1 = lib.File("x.png");
        var f2 = lib.File("y.png");
        FolderSeed.Put(lib.Db, a, f1);
        FolderSeed.Put(lib.Db, sub, f2);

        Assert.Equal([$"{f1} x (2).jpg", $"{f2} x.jpg/y.jpg"], await lib.PlanAsync(Folder(a, true, "{name}")));
    }

    [Fact]
    public async Task Text_files_never_share_a_name()
    {
        await using var lib = await Lib.NewAsync();
        var jpg = lib.File("a.jpg");
        var png = lib.File("a.png", "png");
        var txt = lib.File("a.txt", "txt");
        var b = lib.File("b.txt", "txt");
        var bjpg = lib.File("b.jpg");

        var rows = await lib.PlanAsync(Selection([jpg, png, txt, b, bjpg], text: true));
        var without = await lib.PlanAsync(Selection([jpg, png, txt, b, bjpg]));

        Assert.Equal([$"{jpg} a.jpg", $"{png} a (2).png", $"{txt} a (3).txt", $"{b} b.txt", $"{bjpg} b (2).jpg"], rows);
        Assert.Equal([$"{jpg} a.jpg", $"{png} a.png", $"{txt} a.txt", $"{b} b.txt", $"{bjpg} b.jpg"], without);
    }

    [Fact]
    public async Task A_path_that_cannot_fit_is_planned_as_failed()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.File("a long enough name.png");
        var g = lib.File("g.png", "ai");

        var rows = await lib.PlanAsync(new ExportRequest("/" + new string('t', 236), [f], null, false, "{name}", false));
        // 11 units are left below this target: "gggggggg.ai" fits, its text file "gggggggg.txt" does not.
        var tight = new ExportRequest("/" + new string('t', 227), [g], null, false, "gggggggg", false);
        var withText = tight with { TextFiles = true };
        var preview = await lib.Planner.PreviewAsync(
            new ExportRequest("/" + new string('t', 236), [f], null, false, "{name}", false), 5, Ct);

        Assert.Equal([$"{f} a long enough name.jpg failed path_too_long"], rows);
        Assert.Equal([$"{g} gggggggg.ai"], await lib.PlanAsync(tight));
        Assert.Equal([$"{g} gggggggg.ai failed path_too_long"], await lib.PlanAsync(withText));
        Assert.Equal(1, preview.Files);
        Assert.Empty(preview.Names);
    }

    [Fact]
    public async Task Preview_equals_plan()
    {
        await using var lib = await Lib.NewAsync();
        var random = new Random(11);
        string[] names = ["a", "A", "a (2)", "b", "b.x", "", "CON"];
        string[] exts = ["jpg", "png", "txt"];
        var files = Enumerable.Range(0, 60)
            .Select(_ => lib.File(names[random.Next(names.Length)] + ".png", exts[random.Next(exts.Length)], random.Next(1, 100)))
            .ToArray();
        var root = await lib.Folders.Create("root");
        long[] tree = [root, await lib.Folders.Create("a.jpg", root), await lib.Folders.Create("b", root)];
        foreach (var file in files) FolderSeed.Put(lib.Db, tree[random.Next(3)], file);
        var tag = TagSeed.Tag(lib.Db, "wlop", "artist");
        TagSeed.Give(lib.Db, tag, [.. files.Where(_ => random.Next(2) == 0)]);
        string[] patterns = ["{name}", "[{artist}/]{name}", "{number} {name}", "{artist}{name}"];

        for (var round = 0; round < 40; round++)
        {
            var pattern = patterns[random.Next(patterns.Length)];
            var text = random.Next(2) == 0;
            var request = random.Next(2) == 0
                ? Selection([.. files.OrderBy(_ => random.Next()).Take(random.Next(1, files.Length))], pattern, text)
                : Folder(root, random.Next(2) == 0, pattern, text);
            var rows = await lib.PlanAsync(request);
            var count = random.Next(0, 12);

            var preview = await lib.Planner.PreviewAsync(request, count, Ct);

            Assert.Equal(rows.Select(r => r[(r.IndexOf(' ') + 1)..]).Take(count), preview.Names);
            Assert.Equal(rows.Count, preview.Files);
            var bytes = rows.Sum(r => long.Parse(lib.Folders.Query($"SELECT size FROM files WHERE id = {r[..r.IndexOf(' ')]}")[0]));
            Assert.Equal(bytes, preview.Bytes);
        }
    }

    [Fact]
    public async Task Plan_is_made_once()
    {
        await using var lib = await Lib.NewAsync();
        var (f, g) = (lib.File("f.png"), lib.File("g.png"));
        var job = lib.Job();

        await lib.Planner.PlanAsync(job, Selection([f]), Ct);
        await lib.Planner.PlanAsync(job, Selection([g, f]), Ct);

        Assert.Equal([$"{f} f.jpg"], lib.Rows(job));
    }

    [Fact]
    public async Task An_invalid_pattern_throws_and_has_no_preview_names()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.File("f.png", size: 3);
        var job = lib.Job();

        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => lib.Planner.PlanAsync(job, Selection([f], "{nope}"), Ct));
        Assert.Equal("export_pattern_invalid", failed.Message);
        var preview = await lib.Planner.PreviewAsync(Selection([f], "{nope}"), 5, Ct);

        Assert.Empty(lib.Rows(job));
        Assert.Equal((1, 3L), (preview.Files, preview.Bytes));
        Assert.Empty(preview.Names);
    }

    [Fact]
    public async Task Trash_and_missing_files_are_left_out()
    {
        await using var lib = await Lib.NewAsync();
        var (f, trashed, g) = (lib.File("f.png", size: 1), lib.File("t.png", size: 2), lib.File("g.png", size: 4));
        var a = await lib.Folders.Create("A");
        var sub = await lib.Folders.Create("gone", a);
        FolderSeed.Put(lib.Db, a, f, trashed, g);
        FolderSeed.Put(lib.Db, sub, trashed);
        lib.Folders.Execute($"UPDATE files SET status = 'trashed' WHERE id = {trashed}");

        var selection = await lib.PlanAsync(Selection([f, trashed, 9999, g], "{number} {name}"));
        var folder = await lib.PlanAsync(Folder(a, true));
        var preview = await lib.Planner.PreviewAsync(Selection([f, trashed, 9999, g]), 5, Ct);

        // What was chosen and is left out by now is in the plan with its outcome, after what will be written.
        Assert.Equal([$"{f} 1 f.jpg", $"{g} 2 g.jpg", $"{trashed} t.jpg in_trash", "9999  gone"], selection);
        Assert.Equal([$"{f} 1 f.jpg", $"{g} 2 g.jpg"], folder);
        Assert.Equal((2, 5L), (preview.Files, preview.Bytes));
    }

    [Fact]
    public async Task Tags_as_shown()
    {
        long f = 0;
        await using var lib = await Lib.NewAsync(db =>
        {
            f = SearchSeed.Insert(db, s => s.Names.Add("f.png"));
            var old = TagSeed.Tag(db, "artoria", "character");
            var saber = TagSeed.Tag(db, "saber", "character");
            var fate = TagSeed.Tag(db, "fate/stay_night", "series");
            var sky = TagSeed.Tag(db, "sky");
            TagSeed.Synonym(db, old, saber);
            TagSeed.Parent(db, saber, fate);
            TagSeed.Give(db, old, f);
            TagSeed.Give(db, sky, f);
        });

        var rows = await lib.PlanAsync(Selection([f], "{character}/{series}"));

        Assert.Equal([$"{f} saber/fate_stay_night.png"], rows);
    }

    [Fact]
    public async Task Tokens_from_the_file()
    {
        await using var lib = await Lib.NewAsync();
        // 2026-12-21 23:00 UTC is already the 22nd two hours to the east.
        var f = lib.File("first.png", imported: new DateTimeOffset(2026, 12, 21, 23, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds());
        lib.Folders.Execute($"INSERT INTO file_names(file_id, name, source, first_seen) VALUES ({f}, 'second.png', 'download', 0)");
        lib.Folders.Execute($"UPDATE files SET rating = 1, md5 = x'{new string('a', 32)}', sha256 = x'{new string('b', 64)}' WHERE id = {f}");

        var rows = await lib.PlanAsync(Selection([f], "{name} {date} {rating}/{md5}/{hash}"));

        Assert.Equal(
            [$"{f} first 2026-12-22 sensitive/{new string('a', 32)}/{new string('b', 64)}.jpg"], rows);
    }

    [Fact]
    [Trait("Category", "Performance")]
    public async Task Planning_100000_files_is_quick()
    {
        await using var lib = await Lib.NewAsync();
        var files = SearchSeed.InsertMany(lib.Db, 100_000, (s, i) => s.Names.Add(i % 2 == 0 ? "same.png" : $"file {i}.png"));
        var tag = TagSeed.Tag(lib.Db, "wlop", "artist");
        TagSeed.Give(lib.Db, tag, [.. files.Take(1_000)]);
        var job = lib.Job();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        await lib.Planner.PlanAsync(job, Selection([.. files], "[{artist}/]{name}", text: true), Ct);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
        Assert.Equal("100000,100000", lib.Folders.Query("SELECT count(*), count(DISTINCT lower(rel_path)) FROM export_items")[0]);
    }

    [Fact]
    public void Text_of_tags()
    {
        List<ExportTag> tags =
        [
            new(1, new TagRef("artist", "wlop")),
            new(0, new TagRef("", "sky")),
            new(0, new TagRef("", "blue_eyes")),
        ];

        Assert.Equal("blue_eyes\nsky\nartist:wlop\nrating:explicit\n", TagTextFile.Lines(tags, FileRating.Explicit));
        Assert.Equal("blue_eyes\nsky\nartist:wlop\n", TagTextFile.Lines(tags, null));
        Assert.Equal("rating:general\n", TagTextFile.Lines([], FileRating.General));
        Assert.Equal("", TagTextFile.Lines([], null));
        Assert.Equal("a.b/c.d.txt", TagTextFile.PathFor("a.b/c.d.jpg"));
    }

    [Fact]
    public void The_request_survives_the_job_payload()
    {
        var request = new ExportRequest("D:\\out", [3, 1], null, false, "{name}", true);

        var json = JsonSerializer.Serialize(request.ToPayload(), JobJson.Default.ExportJobPayload);
        var read = ExportRequest.From(JsonSerializer.Deserialize(json, JobJson.Default.ExportJobPayload)!);

        Assert.Equal(("D:\\out", (long?)null, false, "{name}", true), (read.Target, read.Folder, read.Subfolders, read.Pattern, read.TextFiles));
        Assert.Equal([3L, 1L], read.Files!);
    }
}
