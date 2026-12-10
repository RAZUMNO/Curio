namespace TagSystem.Media.Imaging;

public readonly record struct PHashResult(ulong Hash, double Detail);

/// <summary>
/// Classic 64-bit DCT pHash plus a detail measure (spec §6.2, ST-M1-6). The bit layout is persistent data
/// (<c>files.phash</c>): bit <c>i</c> (value <c>1 &lt;&lt; i</c>) is the i-th coefficient of the top-left 8x8 DCT block in
/// row-major order (DC is bit 0), set when the coefficient is above the median of the 63 AC coefficients.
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
