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

    [Theory]
    [InlineData("Shown", false)]
    [InlineData("Failed", true)]
    [InlineData("TimedOut", false)]   // the window may still come: a second one would open beside it
    [InlineData(null, true)]          // a folder, or not Windows: there is no native step
    public void The_command_runs_only_when_the_shell_did_not_show_the_file(string? native, bool command)
    {
        var (asked, ran) = (0, 0);
        Func<RevealInFolder.ShellSelect>? select = native is null
            ? null
            : () =>
            {
                asked++;
                return Enum.Parse<RevealInFolder.ShellSelect>(native);
            };

        RevealInFolder.Reveal(select, () => ran++);

        Assert.Equal(native is null ? 0 : 1, asked);
        Assert.Equal(command ? 1 : 0, ran);
    }

    [Fact]
    public void The_shell_answers_failure_for_a_path_that_does_not_exist()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("The Windows shell exists on Windows only.");
            return;
        }

        using var tmp = new TempDir();

        // It fails while the name is parsed, so no window opens.
        Assert.Equal(RevealInFolder.ShellSelect.Failed, RevealInFolder.SelectInShell(Path.Combine(tmp.Path, "gone.png")));
    }
}
