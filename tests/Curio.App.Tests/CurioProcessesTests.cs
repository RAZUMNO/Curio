using Curio.App.Services;

namespace Curio.App.Tests;

public sealed class CurioProcessesTests
{
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "CurioApp");

    private static CurioProcesses Running(params RunningProcess[] processes) => new(_ => processes, 1, "Curio");

    // A path is relative to the program folder; null is one that cannot be read.
    [Theory]
    [InlineData("Curio", "current/Curio.exe", true, false)]
    [InlineData("curio", "CURRENT/CURIO.EXE", true, false)]
    [InlineData("Curio", "Curio.exe", true, false)]
    [InlineData("Curio", null, true, false)]
    [InlineData("Curio", "../CurioApp2/current/Curio.exe", false, false)]
    [InlineData("Curio", "../Elsewhere/Curio.exe", false, false)]
    [InlineData("Curio", "current/../../Elsewhere/Curio.exe", false, false)]
    [InlineData("Update", "Update.exe", false, true)]
    [InlineData("update", "UPDATE.EXE", false, true)]
    [InlineData("Update", null, false, false)]
    [InlineData("Update", "current/Update.exe", false, false)]
    [InlineData("Update", "../Another/Update.exe", false, false)]
    [InlineData("Other", "current/Curio.exe", false, false)]
    [InlineData("Other", "Update.exe", false, false)]
    public void Other_copies_and_the_update_program_are_told_apart(string name, string? path, bool copy, bool update)
    {
        var processes = Running(new RunningProcess(2, name, path is null ? null : Path.Combine(Folder, path)));

        Assert.Equal((copy, update), (processes.OtherCopyRuns(Folder), processes.UpdateRuns(Folder)));
    }

    [Fact]
    public void We_are_not_another_copy_of_ourselves()
    {
        var self = new RunningProcess(1, "Curio", Path.Combine(Folder, "current", "Curio.exe"));

        Assert.False(Running(self).OtherCopyRuns(Folder));
        Assert.True(Running(self, self with { Id = 2 }).OtherCopyRuns(Folder + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void Off_Windows_nothing_is_found()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows looks for real processes");
        var processes = CurioProcesses.OfThisPc();

        Assert.False(processes.OtherCopyRuns(Folder));
        Assert.False(processes.UpdateRuns(Folder));
    }
}
