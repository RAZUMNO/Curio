using Curio.Media.Platform;

namespace Curio.Media.Tests;

public sealed class KnownClientRootsTests
{
    private static WindowsKnownClientRoots.Volume Drive(string root, DriveType type, string label, List<string> asked) =>
        new(root, () => type, () => { asked.Add(root + " ready"); return true; }, () => { asked.Add(root + " label"); return label; });

    // A disconnected network drive stalls on anything but its type (final review K-5).
    [Fact]
    public void A_network_drive_is_not_asked_for_its_label()
    {
        List<string> asked = [];

        var roots = WindowsKnownClientRoots.Roots([Drive(@"Z:\", DriveType.Network, "Google Drive", asked),
            Drive(@"G:\", DriveType.Fixed, "Google Drive", asked), Drive(@"D:\", DriveType.Removable, "Data", asked)]).ToList();

        Assert.Equal([("Google Drive", @"G:\")], roots);
        Assert.DoesNotContain(asked, a => a.StartsWith('Z'));
    }
}
