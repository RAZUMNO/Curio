namespace Curio.Online.Updates;

/// <summary>Who may make a new version of Curio (MU spec §9). No setting, variable or argument adds to these.</summary>
public static class ReleaseKeys
{
    /// <summary>
    /// The Base64 of each public key's SubjectPublicKeyInfo: the everyday key and the spare, as <c>Curio.Release keygen</c>
    /// prints them. While there is none, no update is ever accepted.
    /// </summary>
    public static IReadOnlyList<string> All { get; } = [];
}
