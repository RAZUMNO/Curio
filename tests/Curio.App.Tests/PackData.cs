using Curio.App.Themes;
using Xunit;

namespace Curio.App.Tests;

/// <summary>Every theme there is, for the tests that each pack must pass.</summary>
public static class PackData
{
    public static TheoryData<string> Keys() => [.. ThemeList.All.Select(e => e.Key)];

    /// <summary>Each theme in each mode it has; a night-only theme has no light one.</summary>
    public static TheoryData<string, bool> PacksAndModes()
    {
        var data = new TheoryData<string, bool>();
        foreach (var entry in ThemeList.All)
        {
            data.Add(entry.Key, true);
            if (!NightOnly.Contains(entry.Key)) data.Add(entry.Key, false);
        }

        return data;
    }

    // Named here: a pack cannot be made while the test data is, off the UI thread. ThemeKitTests holds it to the packs.
    public static IReadOnlyList<string> NightOnly { get; } = ["silver-palace"];
}
