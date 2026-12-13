namespace TagSystem.Media.Imaging;

public readonly record struct PHashResult(ulong Hash, double Detail);

/// <summary>
/// Classic 64-bit DCT pHash plus a detail measure (spec §6.2, ST-M1-6). The bit layout is persistent data
/// (<c>files.phash</c>): bit <c>i</c> (value <c>1 &lt;&lt; i</c>) is the i-th coefficient of the top-left 8x8 DCT block in
/// row-major order (DC is bit 0), set when the coefficient is above the median of the 63 AC coefficients. The DCT is
/// the plain (unnormalised) DCT-II, <c>sum f(x) cos(pi/32 (x + 1/2) k)</c> along each axis, so a flat block of level L
/// has DC = 1024 L. Coefficients smaller than <c>1e-9 (|DC| + 1)</c> are floating-point rounding noise (a flat image's
/// ACs are about 1e-13 and could differ between <c>Math.Cos</c> implementations) and count as 0, so a flat image hashes
/// the same on every OS (1 for any non-black level, 0 for black).
/// <para>
/// <b>Detail</b> = <c>sqrt(sum of the 63 squared AC coefficients) / (32 * 255)</c> over the same top-left 8x8 block,
/// i.e. the unnormalised DCT AC energy relative to a full-range 32x32 block. 0 means flat; practical values run
/// 0..about 10 (a full-range 1-px checkerboard is far above the 8x8 block, but a ramp of 0..255 gives 6.6). The
/// <c>LowDetailFloor</c> setting is on this scale and defaults to 0.02. Measured with the test images in
/// <c>PHashImages</c> (400x300 or 256x256 sources, shrunk to 32x32 by the reader):
/// <code>
/// flat (any level)                           0
/// JPEG Q75, level 128 + noise sd 3           0.0096-0.0097   (below the floor: no detail)
/// 1 grey level ramp, PNG                     0.043
/// blurred noise sd 2 (sigma 4 / 12)          0.049 / 0.117
/// near-blank 3 level ramp, JPEG Q75          0.072
/// blurred noise sd 6 (soft focus)            0.141
/// gaussian noise sd 60 (64x64)               0.53
/// 1/f photo (sigma 2..50 octaves, sd 40)     2.08-2.19
/// grid line art (8 px lines / 64 px)         2.94
/// full-width ramp 0..255                     6.55
/// </code>
/// An independent review measured the same classes at 1/f photos 1.6-2.4, text scan 1.3, soft focus 0.4, line art 0.25,
/// near-blank JPEG 0.035-0.051 and near-flat noisy JPEG 0.001-0.005; the 0.02 default separates the classes that carry
/// no usable structure (flat, near-flat) from the rest in every one of these sets.
/// </para>
/// </summary>
public static class PHash
{
    private const int N = 32;
    private static readonly double[] Cos = BuildCos();

    private static double[] BuildCos()
    {
        var c = new double[N * N];
        for (var k = 0; k < N; k++)
            for (var n = 0; n < N; n++)
                c[k * N + n] = Math.Cos(Math.PI / N * (n + 0.5) * k);
        return c;
    }

    public static PHashResult Compute(ReadOnlySpan<byte> grey32x32)
    {
        if (grey32x32.Length != N * N) throw new ArgumentException("Expected 32x32 greyscale.", nameof(grey32x32));
        Span<double> rows = stackalloc double[N * 8];        // DCT along x; only the first 8 frequencies are needed
        for (var y = 0; y < N; y++)
            for (var k = 0; k < 8; k++)
            {
                double s = 0;
                for (var x = 0; x < N; x++) s += grey32x32[y * N + x] * Cos[k * N + x];
                rows[y * 8 + k] = s;
            }

        Span<double> block = stackalloc double[64];          // then along y
        for (var v = 0; v < 8; v++)
            for (var u = 0; u < 8; u++)
            {
                double s = 0;
                for (var y = 0; y < N; y++) s += rows[y * 8 + u] * Cos[v * N + y];
                block[v * 8 + u] = s;
            }

        var noise = 1e-9 * (Math.Abs(block[0]) + 1);
        for (var i = 0; i < 64; i++)
            if (Math.Abs(block[i]) < noise) block[i] = 0;

        Span<double> ac = stackalloc double[63];
        block[1..].CopyTo(ac);
        double energy = 0;
        foreach (var a in ac) energy += a * a;
        ac.Sort();
        var median = ac[31];                                  // 63 values: the middle one
        ulong hash = 0;
        for (var i = 0; i < 64; i++)
            if (block[i] > median) hash |= 1UL << i;
        return new PHashResult(hash, Math.Sqrt(energy) / (N * 255.0));
    }
}
