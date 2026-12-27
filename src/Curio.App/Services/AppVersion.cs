using Curio.Core.Updates;

namespace Curio.App.Services;

/// <summary>The version of the running program, from <c>Directory.Build.props</c>.</summary>
public static class AppVersion
{
    // The assembly has a fourth part, which a release does not.
    public static Version Current { get; } = typeof(AppVersion).Assembly.GetName().Version is { } v
        ? new Version(v.Major, v.Minor, v.Build)
        : new Version(0, 0, 0);

    public static string Text { get; } = ReleaseVersion.Text(Current);
}
