namespace Curio.Online.Updates;

/// <summary>Who may make a new version of Curio (MU spec §9). No setting, variable or argument adds to these.</summary>
public static class ReleaseKeys
{
    /// <summary>
    /// The Base64 of each public key's SubjectPublicKeyInfo, as <c>Curio.Release keygen</c> prints it. Their private halves
    /// are the owner's alone. docs/releasing.md says when and how to change them.
    /// </summary>
    public static IReadOnlyList<string> All { get; } =
    [
        // The everyday key: every release is signed with it.
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEoqJl/e9hib1ztfLb03xCe83qQlNOjjBp4+2w/gdlrCqkQjSIKn6Nkj2oyDZ8tuVepF7DxACgiTjbmg9baA5/Yg==",
        // The spare, never uploaded: it takes over when the everyday key is lost or somebody else may know it.
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEEGAeY5JX6CtNaHX6STbBHsZM0Ys7BPM70nyOcfBOVRdCBHMyIcE5ekP4R7czzOcmOKrtH2gs9+j1vs/+knFhxg==",
    ];
}
