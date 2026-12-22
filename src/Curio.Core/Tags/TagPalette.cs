namespace Curio.Core.Tags;

/// <summary>The colours a tag group can have (spec §3.1). The App maps each to a theme token.</summary>
public static class TagPalette
{
    public static IReadOnlyList<string> Names { get; } = Array.AsReadOnly(["blue", "red", "green", "purple", "amber", "teal", "pink", "grey"]);
}
