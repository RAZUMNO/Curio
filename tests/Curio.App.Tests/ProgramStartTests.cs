using Xunit;

namespace Curio.App.Tests;

/// <summary>What <see cref="Program"/> does before the first window.</summary>
public sealed class ProgramStartTests
{
    // A program that Curio starts inherits the working folder, and Windows cannot rename a folder that one works in: a
    // browser left open would make every update fail.
    [Fact]
    public void On_Windows_the_working_folder_leaves_the_program_folder()
    {
        var asked = new List<string>();

        Program.LeaveProgramFolder(windows: true, "elsewhere", asked.Add);

        Assert.Equal(["elsewhere"], asked);
    }

    [Fact]
    public void Elsewhere_the_working_folder_stays()
    {
        var asked = new List<string>();

        Program.LeaveProgramFolder(windows: false, "elsewhere", asked.Add);

        Assert.Empty(asked);
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(ArgumentException))]
    [InlineData(typeof(System.Security.SecurityException))]
    public void A_working_folder_that_cannot_be_set_does_not_stop_the_start(Type failure) =>
        Program.LeaveProgramFolder(windows: true, "elsewhere", _ => throw (Exception)Activator.CreateInstance(failure)!);
}
