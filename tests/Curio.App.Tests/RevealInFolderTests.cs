using Curio.App.Services;
using Curio.Data.Tests;

namespace Curio.App.Tests;

public class RevealInFolderTests
{
    [Fact]
    public void Selecting_a_file_always_quotes_the_path()
    {
        Assert.Equal("/select,\"" + @"C:\Media\a.png" + "\"", RevealInFolder.ExplorerArguments(@"C:\Media\a.png", select: true));
        Assert.Equal("/select,\"" + @"C:\My Media\a b.png" + "\"", RevealInFolder.ExplorerArguments(@"C:\My Media\a b.png", select: true));
        // Explorer splits an unquoted path at a comma.
        Assert.Equal("/select,\"" + @"C:\Media\a,b.png" + "\"", RevealInFolder.ExplorerArguments(@"C:\Media\a,b.png", select: true));
    }

    [Fact]
    public void Opening_a_folder_drops_the_trailing_backslash()
    {
        Assert.Equal("\"C:\\My Media\"", RevealInFolder.ExplorerArguments(@"C:\My Media\", select: false));
        Assert.Equal("\"\\\\server\\share\"", RevealInFolder.ExplorerArguments(@"\\server\share\", select: false));
        Assert.Equal(@"C:\", RevealInFolder.ExplorerArguments(@"C:\", select: false));
    }

    [Theory]
    [InlineData("C:\\a\" /root,x.png")]
    [InlineData("")]
    public void A_path_with_a_quote_or_no_path_is_refused(string path) =>
        Assert.Throws<ArgumentException>(() => RevealInFolder.ExplorerArguments(path, select: true));

    [Fact]
    public void A_missing_file_opens_its_nearest_existing_folder()
    {
        using var tmp = new TempDir();
        var file = Path.Combine(tmp.Path, "a.png");
        File.WriteAllText(file, "x");

        Assert.Equal((file, true), RevealInFolder.Target(file));
        Assert.Equal((tmp.Path, false), RevealInFolder.Target(Path.Combine(tmp.Path, "gone.png")));
        Assert.Equal((tmp.Path, false), RevealInFolder.Target(Path.Combine(tmp.Path, "no", "such", "gone.png")));
        Assert.Equal((tmp.Path, false), RevealInFolder.Target(tmp.Path + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void A_path_that_is_not_full_is_refused() => Assert.Throws<ArgumentException>(() => RevealInFolder.Target("a.png"));
}
