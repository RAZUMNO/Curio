using TagSystem.Core.Thumbs;

namespace TagSystem.Core.Tests;

public sealed class AnimationTimingTests
{
    // Browsers show a frame whose delay is 10 ms or less (GIF: 0 or 1 centisecond) for 100 ms.
    [Theory]
    [InlineData(-5, 100)]
    [InlineData(0, 100)]
    [InlineData(1, 100)]
    [InlineData(10, 100)]
    [InlineData(11, 11)]
    [InlineData(20, 20)]
    [InlineData(100, 100)]
    [InlineData(5000, 5000)]
    public void Effective_delay_follows_the_browser_convention(int raw, int effective) =>
        Assert.Equal(effective, AnimationTiming.EffectiveDelayMs(raw));
}
