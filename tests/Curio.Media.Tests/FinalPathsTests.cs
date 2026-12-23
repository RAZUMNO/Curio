using System.Diagnostics;
using Curio.Media.Files;

namespace Curio.Media.Tests;

public class FinalPathsTests
{
    [Theory]
    [InlineData(@"\\?\UNC\localhost\c$\Users\me", @"c:\Users\me")]
    [InlineData(@"\\?\UNC\127.0.0.1\D$", @"D:\")]
    [InlineData(@"\\?\UNC\my-pc\C$\x", @"C:\x")]
    [InlineData(@"\\?\UNC\nas\c$\x", null)]
    [InlineData(@"\\?\UNC\localhost\share\x", null)]
    [InlineData(@"\\?\C:\x", null)]
    public void An_administrative_share_of_this_computer_is_its_drive(string final, string? local) =>
        Assert.Equal(local, FinalPaths.LocalDrivePath(final, "MY-PC"));

    [Fact]
    public void Outside_Windows_the_final_path_is_the_real_one()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the other side is tested there");
        var tmp = Directory.CreateTempSubdirectory();
        try
        {
            var real = tmp.CreateSubdirectory("real").FullName;
            var link = Directory.CreateSymbolicLink(Path.Combine(tmp.FullName, "link"), real).FullName;

            Assert.Equal(new FinalPaths().Final(real), new FinalPaths().Final(link));
        }
        finally
        {
            tmp.Delete(recursive: true);
        }
    }

    [Fact]
    public void Windows_names_a_folder_the_same_through_a_junction_and_a_subst_drive()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        var finals = new FinalPaths();
        var tmp = Directory.CreateTempSubdirectory();
        string? drive = null;
        try
        {
            var real = tmp.CreateSubdirectory("a folder with a long name").FullName;
            var expected = finals.Final(real);
            Assert.StartsWith(@"\\?\Volume{", expected, StringComparison.Ordinal);

            var junction = Path.Combine(tmp.FullName, "junction");
            Run($"/c mklink /J \"{junction}\" \"{real}\"");
            Assert.Equal(expected, finals.Final(junction));

            var letter = "ZYXWVUTSRQ".First(c => !Directory.Exists($@"{c}:\"));
            Run($"/c subst {letter}: \"{real}\"");
            drive = $"{letter}:";
            Assert.Equal(expected!.TrimEnd('\\'), finals.Final(drive + @"\")!.TrimEnd('\\'));

            Assert.Null(finals.Final(Path.Combine(tmp.FullName, "nowhere")));
            Directory.Delete(junction);
        }
        finally
        {
            if (drive is not null) Run($"/c subst {drive} /D");
            tmp.Delete(recursive: true);
        }

        static void Run(string arguments)
        {
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", arguments) { CreateNoWindow = true })!;
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }
    }
}
