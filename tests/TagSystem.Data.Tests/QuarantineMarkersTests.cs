using TagSystem.Core.Library;
using TagSystem.Data.Maintenance;

namespace TagSystem.Data.Tests;

public class QuarantineMarkersTests
{
    private static LibraryLayout Layout(TempDir tmp) =>
        new(tmp.Path, Path.Combine(tmp.Path, "files"), Path.Combine(tmp.Path, "backups"));

    [Fact]
    public void Leftover_markers_are_collected_once()
    {
        using var tmp = new TempDir();
        var m = new QuarantineMarkers(Layout(tmp));
        using (m.Enter("cleared")) { }
        _ = m.Enter("staged:abc");                       // simulates a crash: never disposed
        Assert.Equal(new[] { "staged:abc" }, m.CollectLeftovers());
        Assert.Empty(m.CollectLeftovers());
    }

    [Fact]
    public void Same_key_on_one_thread_gets_separate_markers()
    {
        using var tmp = new TempDir();
        var m = new QuarantineMarkers(Layout(tmp));
        var outer = m.Enter("k");
        var inner = m.Enter("k");
        inner.Dispose();
        outer.Dispose();
        Assert.Empty(m.CollectLeftovers());
        _ = m.Enter("a");
        _ = m.Enter("b");
        Assert.Equal(["a", "b"], m.CollectLeftovers().Order());
    }

    [Fact]
    public void Dispose_does_not_throw_when_the_marker_is_already_gone_and_is_idempotent()
    {
        using var tmp = new TempDir();
        var layout = Layout(tmp);
        var m = new QuarantineMarkers(layout);
        var h = m.Enter("x");
        foreach (var f in Directory.GetFiles(layout.DecodingDir)) File.Delete(f);
        h.Dispose();
        h.Dispose();
    }

    [Fact]
    public void Collect_without_a_decoding_dir_is_empty()
    {
        using var tmp = new TempDir();
        Assert.Empty(new QuarantineMarkers(Layout(tmp)).CollectLeftovers());
    }
}
