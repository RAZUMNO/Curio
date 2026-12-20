using TagSystem.Media.Imaging;

[assembly: AssemblyFixture(typeof(TagSystem.Media.Tests.SvgFontWarmUpFixture))]

namespace TagSystem.Media.Tests;

/// <summary>
/// Runs the process' shared SVG font warm-up (<see cref="SvgFontWarmUp.Shared"/>) once, before any test, with a slot and a
/// gate of its own (ts-ahp.31). Tests that count the slots, leases and markers of their own renders then never see it: by
/// the time they render, the warm-up is done. Without this, the first SVG render of the run would warm up with that test's
/// slots and gate.
/// </summary>
public sealed class SvgFontWarmUpFixture : IAsyncLifetime
{
    public async ValueTask InitializeAsync()
    {
        VipsSetup.EnsureInitialized();
        await SvgFontWarmUp.Shared.WhenReady(new DecodeMemoryGate(), new SemaphoreSlim(1, 1)).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => default;
}
