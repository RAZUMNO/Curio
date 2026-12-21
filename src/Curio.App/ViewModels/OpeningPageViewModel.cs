using CommunityToolkit.Mvvm.ComponentModel;
using Curio.App.Resources;
using Curio.App.Services;

namespace Curio.App.ViewModels;

/// <summary>
/// What the user sees while a library opens: the current stage, an indeterminate progress bar, and whether a Cancel button
/// means anything. The host reports stages from its opening thread, so the shell posts each one here.
/// </summary>
public sealed partial class OpeningPageViewModel : ObservableObject
{
    [ObservableProperty]
    private OpenStage _stage = OpenStage.Locking;

    /// <summary>The sentence for <see cref="Stage"/>; the opening page shows it over the progress bar.</summary>
    public string StageText => StringsFor(Stage);

    /// <summary>
    /// True while the database is being updated. Cancelling then would leave the library half migrated, so there is no Cancel
    /// button (spec §3, ST-M1-8).
    /// </summary>
    public bool CanCancel => Stage != OpenStage.Migrating;

    /// <summary>Called by the shell for each stage the host reports (it posts to the UI thread first).</summary>
    public void StageChanged(OpenStage stage) => Stage = stage;

    partial void OnStageChanged(OpenStage value)
    {
        OnPropertyChanged(nameof(StageText));
        OnPropertyChanged(nameof(CanCancel));
    }

    private static string StringsFor(OpenStage stage) => stage switch
    {
        OpenStage.Locking => Strings.OpenStageLocking,
        OpenStage.Migrating => Strings.OpenStageMigrating,
        OpenStage.Repairing => Strings.OpenStageRepairing,
        _ => Strings.OpenStageChecking,
    };
}