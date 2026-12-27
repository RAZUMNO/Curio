using Curio.Data.Library;
using Curio.Media.Files;

namespace Curio.Data.Tests;

public sealed class ProgramFolderCheckTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    private string Program => Path.Combine(_tmp.Path, "CurioApp");

    private bool Holds(string path) => ProgramFolderCheck.Holds(Program, path, new FinalPaths());

    [Fact]
    public void Every_spelling_of_the_folder_and_what_is_in_it_is_inside()
    {
        Directory.CreateDirectory(Program);

        Assert.True(Holds(Program));
        Assert.True(Holds(Program + Path.DirectorySeparatorChar));
        Assert.True(Holds(Path.Combine(_tmp.Path, "CURIOAPP", "x")));
        Assert.True(Holds(Path.Combine(_tmp.Path, "elsewhere", "..", "curioapp", "library")));
    }

    [Fact]
    public void A_neighbour_and_the_folder_around_it_are_not()
    {
        Directory.CreateDirectory(Program);

        Assert.False(Holds(_tmp.Path));
        Assert.False(Holds(Program + "2"));
        Assert.False(Holds(Path.Combine(_tmp.Path, "Curio")));
        Assert.False(Holds(Path.Combine(Program, "..", "Curio")));
        Assert.False(ProgramFolderCheck.Holds(null, Program, new FinalPaths()));
    }

    [Fact]
    public void A_link_that_leads_into_it_is_inside()
    {
        Directory.CreateDirectory(Path.Combine(Program, "packages"));
        var link = Path.Combine(_tmp.Path, "link");
        try
        {
            Directory.CreateSymbolicLink(link, Program);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This account may not make links.");
        }

        Assert.True(Holds(Path.Combine(link, "new library")));
        Assert.True(Holds(Path.Combine(link, "packages")));
    }
}
