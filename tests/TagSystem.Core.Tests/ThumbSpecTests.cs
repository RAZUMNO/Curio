using TagSystem.Core.Hashing;
using TagSystem.Core.Thumbs;

namespace TagSystem.Core.Tests;

public class ThumbSpecTests
{
    private static readonly Hash256 Sha = new(0x0123456789ABCDEF, 0, 1, 0xFFFFFFFFFFFFFFFF);

    [Fact]
    public void Source_key_names_the_hash_the_chosen_time_and_the_generator()
    {
        Assert.Equal($"{Sha.ToHex()}:1500:{ThumbSpec.GeneratorVersion}", ThumbSpec.SourceKey(Sha, 1500));
        Assert.Equal($"{Sha.ToHex()}:-1:{ThumbSpec.GeneratorVersion}", ThumbSpec.SourceKey(Sha, null));
        Assert.StartsWith("0123456789abcdef", ThumbSpec.SourceKey(Sha, 0));
    }

    [Fact]
    public void Spec_constants()
    {
        Assert.Equal((256, 768, 80, 1), (ThumbSpec.SmallSide, ThumbSpec.LargeSide, ThumbSpec.WebpQuality, ThumbSpec.GeneratorVersion));
    }
}
