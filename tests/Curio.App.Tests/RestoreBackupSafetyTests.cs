using System.Security.Cryptography;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Import;
using Curio.Data.Library;
using Curio.Media.Files;

namespace Curio.App.Tests;

/// <summary>"Restore newest backup", then the app as it runs by itself: no file may be deleted (final review J-C1).</summary>
public sealed class RestoreBackupSafetyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Picture(HostFixture f, string name, int seed)
    {
        var dir = Path.Combine(f.Tmp.Path, "in");
        Directory.CreateDirectory(dir);
        using var img = ReviewFixture.Photo(400, 300, seed);
        img.WriteToFile(Path.Combine(dir, name));
        return Path.Combine(dir, name);
    }

    private static Task<ImportOutcome> Import(LibraryHost h, string path) =>
        h.Pipeline.ImportAsync(new ImportRequest(path, Path.GetFileName(path), false), Ct);

    private static void Backup(HostFixture f, LibraryHost h) =>
        new Curio.Data.Library.BackupService(h.Session.Layout, h.Session.Db, f.Clock, new FileStore()).Create("daily");

    private static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private static string[] Copies(HostFixture f, string sha) => Directory.GetFiles(f.FilesRoot, sha + ".*", SearchOption.AllDirectories);

    private static async Task RunMaintenance(LibraryHost h)
    {
        h.Maintenance.Start();
        await h.Maintenance.WhenFinishedAsync.WaitAsync(TimeSpan.FromSeconds(60), Ct);
    }

    private static HostOptions Now(HostFixture f) => f.Options() with { MaintenanceDelay = (_, ct) => Task.Delay(1, ct) };

    [Fact]
    public async Task The_held_copy_of_an_import_made_after_the_backup_survives_the_next_opens_and_is_told()
    {
        using var f = new HostFixture();
        string sha;
        await using (var h = await f.OpenAsync(create: true))
        {
            var first = Picture(f, "a.png", 11);
            await Import(h, first);
            using var img = NetVips.Image.NewFromFile(first);
            using var half = img.Resize(0.5);
            half.Jpegsave(Path.Combine(f.Tmp.Path, "in", "small.jpg"), q: 75);
            Backup(f, h);
            f.Clock.Advance(TimeSpan.FromHours(1));
            var small = Path.Combine(f.Tmp.Path, "in", "small.jpg");
            sha = Sha(small);
            Assert.Equal(ImportOutcomeKind.HeldForReview, (await Import(h, small)).Kind);
            File.Delete(small);   // stands for "delete originals": only the held copy is left
        }

        await LibraryRestore.RestoreNewestAsync(f.Root, new FileStore(), f.Clock);
        await using (var h = await f.OpenAsync(options: Now(f)))
        {
            var notice = Assert.Single(h.StartupNotices.OfType<RestoredNotice>());
            Assert.Equal((1, true), (notice.Held, notice.Complete));
            Assert.Equal($"{Strings.BannerRestored} {Strings.BannerRestoredHeldOne}", HostNoticeText.Text(notice));
            await RunMaintenance(h);
            using var c = h.Session.Db.OpenReader();
            var entry = Assert.Single(ReviewItemViewModel.Read(c, h.Session.Layout, Core.Folders.FolderTree.Empty));
            var item = new ReviewItemViewModel(entry);
            Assert.Equal((Strings.ReviewFromRestore, Strings.ReviewOnlyCopy, ReviewMatchKind.None), (item.Explanation, item.Warning, entry.Match.Kind));
        }

        await using (var h = await f.OpenAsync(options: Now(f)))
        {
            Assert.Empty(h.StartupNotices.OfType<RestoredNotice>());
            await RunMaintenance(h);
        }

        Assert.Single(Copies(f, sha));
    }

    [Fact]
    public async Task A_file_the_user_had_live_is_not_purged_because_the_backup_had_it_in_the_Trash()
    {
        using var f = new HostFixture();
        string sha;
        await using (var h = await f.OpenAsync(create: true))
        {
            var p = Picture(f, "b.png", 31);
            sha = Sha(p);
            var id = (await Import(h, p)).FileId!.Value;
            await h.Trash.TrashAsync(id);
            f.Clock.Advance(TimeSpan.FromDays(29.5));
            Backup(f, h);
            await h.Trash.RestoreAsync(id);
            f.Clock.Advance(TimeSpan.FromDays(1));
        }

        await LibraryRestore.RestoreNewestAsync(f.Root, new FileStore(), f.Clock);
        await using (var h = await f.OpenAsync(options: Now(f))) await RunMaintenance(h);
        f.Clock.Advance(TimeSpan.FromDays(60));
        await using (var h = await f.OpenAsync(options: Now(f))) await RunMaintenance(h);

        var copy = Assert.Single(Copies(f, sha));
        Assert.DoesNotContain(".trash", copy, StringComparison.Ordinal);
        Assert.Equal(["inbox"], f.Rows("SELECT status FROM files"));
    }

    // Final review L-4: relocating marks a restored library again; it is looked at in the same session, not at the next open.
    [Fact]
    public async Task Relocating_an_open_restored_library_looks_at_the_new_folder_at_once()
    {
        using var f = new HostFixture();
        await using (var h = await f.OpenAsync(create: true))
        {
            await Import(h, Picture(f, "a.png", 11));
            Backup(f, h);
        }

        await LibraryRestore.RestoreNewestAsync(f.Root, new FileStore(), f.Clock);
        await using var host = await f.OpenAsync();
        var away = Path.Combine(f.Tmp.Path, "copied");
        foreach (var folder in new[] { ".staging", ".trash" }) Directory.CreateDirectory(Path.Combine(away, folder));
        foreach (var path in Directory.GetFiles(f.FilesRoot, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(away, Path.GetRelativePath(f.FilesRoot, path));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(path, to);
        }

        var notices = new List<HostNotice>();
        host.Notice += notices.Add;
        notices.Clear();   // what was found at the open

        var report = await host.RelocateFilesRootAsync(away, verifyAll: false, new Progress<double>(), Ct);

        Assert.Equal(Curio.Data.Maintenance.RelocateResult.Switched, report.Result);
        Assert.True(Assert.Single(notices.OfType<RestoredNotice>()).Complete);
        foreach (var stored in Directory.GetFiles(away, "*.png", SearchOption.AllDirectories)) File.Delete(stored);
        await host.Check.VerifyAllAsync(new Progress<double>(), Ct);
        Assert.Equal([Curio.Data.Maintenance.LibraryCheck.Missing], host.Check.ListFindings().Select(x => x.Kind));
    }
}
