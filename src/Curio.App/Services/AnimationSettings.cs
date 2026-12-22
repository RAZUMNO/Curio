namespace Curio.App.Services;

/// <summary>Whether the grid plays, when the user did not choose (the setting "Play in grid" is null): as Windows does.</summary>
public static partial class AnimationSettings
{
    /// <summary>The Windows setting "Animation effects"; true where there is none, or it cannot be read.</summary>
    public static bool AnimationsEnabled() => !OperatingSystem.IsWindows() || WindowsAnimationsEnabled();

    /// <summary>What the grid plays: the user's choice, else everything or nothing as Windows says.</summary>
    public static PlayInGrid Effective(PlayInGrid? chosen) => Effective(chosen, AnimationsEnabled);

    internal static PlayInGrid Effective(PlayInGrid? chosen, Func<bool> system)
    {
        ArgumentNullException.ThrowIfNull(system);
        return chosen ?? (system() ? PlayInGrid.GifsAndVideos : PlayInGrid.Off);
    }
}
