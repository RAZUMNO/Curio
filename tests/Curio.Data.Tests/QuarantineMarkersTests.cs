using Curio.Core.Library;
using Curio.Data.Maintenance;
using Curio.Media.Files;

namespace Curio.Data.Tests;

public class QuarantineMarkersTests
{
    private static LibraryLayout Layout(TempDir tmp) =>
        new(tmp.Path, Path.Combine(tmp.Path, "files"), Path.Combine(tmp.Path, "backups"));

    private static QuarantineMarkers Markers(TempDir tmp) => new(Layout(tmp), new FileStore());

    [Fact]
    public void Leftover_markers_survive_reading_and_are_gone_after_clearing()
    {
        using var tmp = new TempDir();
        var m = Markers(tmp);
        using (m.Enter("cleared")) { }
        _ = m.Enter("staged:abc");                       // simulates a crash: never disposed
        Assert.Equal(new[] { "staged:abc" }, m.ReadLeftovers());
        Assert.Equal(new[] { "staged:abc" }, m.ReadLeftovers());
        m.ClearLeftovers();
        Assert.Empty(m.ReadLeftovers());
    }

    [Fact]
    public void Same_key_on_one_thread_gets_separate_markers()
    {
        using var tmp = new TempDir();
        var m = Markers(tmp);
        var outer = m.Enter("k");
        var inner = m.Enter("k");
        inner.Dispose();
        outer.Dispose();
        Assert.Empty(m.ReadLeftovers());
        _ = m.Enter("a");
        _ = m.Enter("b");
        Assert.Equal(["a", "b"], m.ReadLeftovers().Order());
    }

    [Fact]
    public void Empty_markers_yield_no_key()
    {
        using var tmp = new TempDir();
        var layout = Layout(tmp);
        Directory.CreateDirectory(layout.DecodingDir);
        File.WriteAllText(Path.Combine(layout.DecodingDir, "half.marker"), "");
        var m = new QuarantineMarkers(layout, new FileStore());
        Assert.Empty(m.ReadLeftovers());
        m.ClearLeftovers();
        Assert.Empty(Directory.GetFiles(layout.DecodingDir));
    }

    [Fact]
    public void Dispose_does_not_throw_when_the_marker_is_already_gone_and_is_idempotent()
    {
        using var tmp = new TempDir();
        var layout = Layout(tmp);
        var m = new QuarantineMarkers(layout, new FileStore());
        var h = m.Enter("x");
        foreach (var f in Directory.GetFiles(layout.DecodingDir)) File.Delete(f);
        h.Dispose();
        h.Dispose();
    }

    [Fact]
    public void Reading_and_clearing_without_a_decoding_dir_is_empty()
    {
        using var tmp = new TempDir();
        var m = Markers(tmp);
        Assert.Empty(m.ReadLeftovers());
        m.ClearLeftovers();
    }

    [Fact]
    public void A_live_marker_of_another_instance_is_no_leftover()
    {
        // An abandoned SVG render keeps its marker until libvips returns, maybe after the library was closed and opened again
        // in this process: the new session must neither report that marker as a crash leftover nor delete it.
        using var tmp = new TempDir();
        var layout = Layout(tmp);
        var closedSession = Markers(tmp);
        var live = closedSession.Enter("staged:live");
        File.WriteAllText(Path.Combine(layout.DecodingDir, "99-crashed.marker"), "staged:crashed");   // a real leftover, as a crash leaves it

        var reopened = Markers(tmp);
        Assert.Equal(["staged:crashed"], reopened.ReadLeftovers());
        reopened.ClearLeftovers();
        Assert.Single(Directory.GetFiles(layout.DecodingDir));            // only the leftover went

        live.Dispose();                                                  // the render returned: its marker goes
        Assert.Empty(Directory.GetFiles(layout.DecodingDir));
        Assert.Empty(Markers(tmp).ReadLeftovers());
    }

    [Fact]
    public void A_marker_file_nobody_in_this_process_holds_is_a_leftover()
    {
        using var tmp = new TempDir();
        var layout = Layout(tmp);
        Directory.CreateDirectory(layout.DecodingDir);
        File.WriteAllText(Path.Combine(layout.DecodingDir, "99-crashed.marker"), "staged:crashed");

        Assert.Equal(["staged:crashed"], Markers(tmp).ReadLeftovers());
    }
}
