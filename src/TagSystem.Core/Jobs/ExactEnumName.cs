namespace TagSystem.Core.Jobs;

/// <summary>
/// Reads an enum member stored by its name (<c>jobs.outcome</c>, report lines): only a member's exact name counts, no
/// number and no other casing. The names of each enum are read once.
/// </summary>
internal static class ExactEnumName
{
    /// <summary>The member named exactly <paramref name="name"/>; false for null, a number, another casing or an unknown name.</summary>
    public static bool TryParse<T>(string? name, out T value) where T : struct, Enum
    {
        if (name is not null && Members<T>.ByName.TryGetValue(name, out value)) return true;
        value = default;
        return false;
    }

    /// <summary>True when <paramref name="name"/> is exactly the name of a member of <typeparamref name="T"/>.</summary>
    public static bool IsName<T>(string? name) where T : struct, Enum => TryParse<T>(name, out _);

    private static class Members<T> where T : struct, Enum
    {
        public static readonly Dictionary<string, T> ByName =
            Enum.GetNames<T>().ToDictionary(n => n, Enum.Parse<T>, StringComparer.Ordinal);
    }
}
