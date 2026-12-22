using Curio.App.Services;

namespace Curio.App.Tests;

public class AnimationSettingsTests
{
    [Theory]
    [InlineData(null, true, PlayInGrid.GifsAndVideos)]
    [InlineData(null, false, PlayInGrid.Off)]
    [InlineData(PlayInGrid.Off, true, PlayInGrid.Off)]
    [InlineData(PlayInGrid.GifsOnly, false, PlayInGrid.GifsOnly)]
    [InlineData(PlayInGrid.GifsAndVideos, false, PlayInGrid.GifsAndVideos)]
    public void Effective_mode_follows_system_when_null(PlayInGrid? chosen, bool system, PlayInGrid expected) =>
        Assert.Equal(expected, AnimationSettings.Effective(chosen, () => system));

    [Fact]
    public void Animations_are_on_outside_Windows()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has a setting of its own");
        Assert.True(AnimationSettings.AnimationsEnabled());
    }

    [Fact]
    public void Windows_query_does_not_throw()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        _ = AnimationSettings.AnimationsEnabled();
    }
}
