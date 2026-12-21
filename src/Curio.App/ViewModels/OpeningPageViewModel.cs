using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;

namespace Curio.App.ViewModels;

/// <summary>
/// Shown while a library opens: the stage sentence and an indeterminate progress bar. There is no Cancel while a
/// migration runs (<see cref="OpenStage.Migrating"/>): stopping in the middle of it would leave the database half moved.
/// </summary>
public sealed partial class OpeningPageViewModel : ObservableObject
{
    private readonly IUiDispatcher _ui;
    private readonly Action _cancel;

    public OpeningPageViewModel(IUiDispatcher ui, Action cancel)
    {
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(cancel);
        _ui = ui;
        _cancel = cancel;
        StageText = Strings.OpenStageOpening;
        CanCancel = true;
    }

    [ObservableProperty]
    public partial string StageText { get; private set; }

    [ObservableProperty]
    public partial bool CanCancel { get; private set; }

    /// <summary>Reports a stage; may be called from the worker thread that opens the library.</summary>
    public void Report(OpenStage stage) => _ui.Post(() => Apply(stage));

    [RelayCommand]
    private void Cancel() => _cancel();

    private void Apply(OpenStage stage)
    {
        StageText = stage switch
        {
            OpenStage.Locking => Strings.OpenStageOpening,
            OpenStage.Migrating => Strings.OpenStageMigrating,
            OpenStage.Repairing => Strings.OpenStageRepairing,
            OpenStage.Ready => Strings.OpenStageReady,
            _ => Strings.OpenStageOpening,
        };
        CanCancel = stage != OpenStage.Migrating;
    }
}
