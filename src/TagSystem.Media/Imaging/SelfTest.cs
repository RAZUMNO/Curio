using System.Security.Cryptography;
using NetVips;

namespace TagSystem.Media.Imaging;

/// <summary>NativeAOT proof (ST-M1-4): decode an image and hash its pixels.</summary>
public static class SelfTest
{
    public static string Run(string imagePath)
    {
        VipsSetup.EnsureInitialized();
        using var image = Image.NewFromFile(imagePath, access: Enums.Access.Sequential);
        var pixels = image.WriteToMemory<byte>();
        return Convert.ToHexStringLower(SHA256.HashData(pixels));
    }

    /// <summary>Collapses a multi-line libvips error (any line ending) into one line, keeping every part.</summary>
    public static string OneLine(string message) => string.Join(
        " | ",
        message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>Which sample formats the bundled libvips really decodes (spec §7.5).</summary>
    public static IReadOnlyList<FormatResult> Formats(string dir)
    {
        VipsSetup.EnsureInitialized();
        var results = new List<FormatResult>();
        foreach (var path in Directory.GetFiles(dir, "sample.*").Order(StringComparer.Ordinal))
        {
            var file = Path.GetFileName(path);
            try
            {
                using var image = Image.NewFromFile(path, access: Enums.Access.Sequential);
                _ = image.Avg();
                results.Add(new FormatResult(file, true, image.Get("vips-loader") as string, null));
            }
            catch (VipsException e)
            {
                results.Add(new FormatResult(file, false, null, OneLine(e.Message)));
            }
        }

        return results;
    }
}

public sealed record FormatResult(string File, bool Decodes, string? Loader, string? Error)
{
    /// <summary>The line printed by <c>--self-test-formats</c>, e.g. <c>sample.heic: ok heifload</c>.</summary>
    public string ToLine() => $"{File}: {(Decodes ? "ok " + Loader : "unsupported " + Error)}";
}
