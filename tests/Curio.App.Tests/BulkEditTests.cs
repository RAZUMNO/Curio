using Curio.App.Services;
using Curio.App.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.ViewModels;
using static Curio.App.Tests.SearchTestSupport;

namespace Curio.App.Tests;

/// <summary>Edits above 5,000 pairs, from the keys to the status bar.</summary>
public class BulkEditTests
{
    private const RawInputModifiers CtrlShift = RawInputModifiers.Control | RawInputModifiers.Shift;

    private readonly FakeClipboardText _clipboard = new() { Text = "sky" };

    private static long Count(GridRefreshTests.Page p, string sql)
    {
        using var c = p.Library.Host!.Session.Db.OpenReader();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return (long)cmd.ExecuteScalar()!;
    }

    private static T Find<T>(GridRefreshTests.Page p, string name) where T : Control =>
        p.Window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void SelectAll(GridRefreshTests.Page p)
    {
        p.ClickTile(0);
        p.Grid.Selection.SelectRange(0, p.Grid.Items.Count - 1);
        Dispatcher.UIThread.RunJobs();
    }

    // Holds the edit after its first transaction until the returned event is set.
    private static (ManualResetEventSlim Release, Func<bool> Written) Hold(GridRefreshTests.Page p)
    {
        var release = new ManualResetEventSlim();
        var written = false;
        p.Library.Edits!.Progressed = _ =>
        {
            Volatile.Write(ref written, true);
            release.Wait(TimeSpan.FromSeconds(60));
        };
        return (release, () => Volatile.Read(ref written));
    }

    [AvaloniaFact]
    public async Task Work_and_its_Cancel_stand_behind_the_message()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(12_000, clipboardText: _clipboard);
        var messages = new ToastHostViewModel(ImmediateUiDispatcher.Instance);
        p.Library.Messages = messages;
        messages.Show(new ToastMessage("Imported 12 files.", []));
        SelectAll(p);
        var (release, written) = Hold(p);
        using var disposeRelease = release;

        p.Press(Key.V, PhysicalKey.V, CtrlShift);
        await p.PumpAsync(written, "the first transaction");
        p.Window.UpdateLayout();

        var strip = Find<MessageStrip>(p, "Messages").FindControl<Border>("Strip")!;
        var work = Find<TextBlock>(p, "ActivityText");
        var cancel = Find<Button>(p, "CancelEditButton");
        double Left(Visual v) => v.TranslatePoint(default, p.Window)!.Value.X;
        Assert.True(strip.IsEffectivelyVisible);
        Assert.True(Left(work) >= Left(strip) + strip.Bounds.Width);
        Assert.True(Left(cancel) >= Left(work) + work.Bounds.Width);
        Assert.True(cancel.IsVisible);
        cancel.Command!.Execute(null);
        release.Set();
        await p.PumpAsync(() => !p.Library.Edits!.IsWorking, "the edit");
        messages.Dispose();
    }

    [AvaloniaFact]
    public async Task A_large_paste_counts_in_the_status_bar_and_cancel_and_ctrl_z_work()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(12_000, clipboardText: _clipboard);
        SelectAll(p);
        var (release, written) = Hold(p);
        using var disposeRelease = release;

        p.Press(Key.V, PhysicalKey.V, CtrlShift);
        await p.PumpAsync(written, "the first transaction");
        Assert.Equal("Tagging 0 of 12,000 files", p.Library.ActivityText);   // the first report is held before it is posted
        var cancel = Find<Button>(p, "CancelEditButton");
        Assert.True(cancel.IsVisible);
        Assert.Equal("Cancel", cancel.Content);
        p.Window.UpdateLayout();
        Snapshots.Capture(p.Window, "bulk-edit-progress");
        cancel.Command!.Execute(null);
        release.Set();
        await p.PumpAsync(() => !p.Library.Edits!.IsWorking, "the edit");

        Assert.False(cancel.IsVisible);
        Assert.Equal("Stopped. 5,000 files were changed.", Assert.Single(p.Toasts.Shown).Text);
        Assert.Equal(5_000, Count(p, "SELECT count(*) FROM file_tags"));
        p.Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Control);
        await p.PumpAsync(() => Count(p, "SELECT count(*) FROM file_tags") == 0, "the undo");
    }

    [AvaloniaFact]
    public async Task A_cancelled_large_archive_keeps_the_rest_in_the_inbox()
    {
        await using var p = await GridRefreshTests.Page.OpenAsync(7_000);
        SelectAll(p);
        var (release, written) = Hold(p);
        using var disposeRelease = release;

        p.Press(Key.A, PhysicalKey.A);
        await p.PumpAsync(written, "the first transaction");
        p.Library.CancelEditCommand!.Execute(null);
        release.Set();

        await p.PumpAsync(() => p.Grid.Items.Count == 2_000, "the archived tiles to leave");
        Assert.Equal(2_000, Count(p, "SELECT count(*) FROM files WHERE status = 'inbox'"));
    }

    [AvaloniaFact]
    public async Task An_import_commits_during_a_large_edit()
    {
        await using var f = new ImportFixture();
        await f.OpenAsync();
        var host = f.Page.Host!;
        await SeedAsync(host, 7_000);
        var files = f.Rows("SELECT id FROM files").Select(long.Parse).ToArray();
        using var release = new ManualResetEventSlim();
        var written = false;
        f.Page.Edits!.Progressed = _ =>
        {
            Volatile.Write(ref written, true);
            release.Wait(TimeSpan.FromSeconds(60));
        };
        var edit = f.Page.Edits.AddAsync(files, [TagFixture.Tag("sky")]);
        await UntilAsync(() => Volatile.Read(ref written), "the first transaction");

        var path = f.Write("new.png");
        File.WriteAllBytes(path, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
        await f.Import.ImportPathsAsync([path]);
        await UntilAsync(() => f.Rows("SELECT count(*) FROM files")[0] == "7001", "the import to commit");

        Assert.False(edit.IsCompleted);
        Assert.Equal(["5000"], f.Rows("SELECT count(*) FROM file_tags"));
        release.Set();
        await edit;
        Assert.Equal(["7000"], f.Rows("SELECT count(*) FROM file_tags"));
    }
}
