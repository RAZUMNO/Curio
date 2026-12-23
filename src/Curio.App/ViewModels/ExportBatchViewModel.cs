using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;

namespace Curio.App.ViewModels;

/// <summary>
/// One export in the Jobs panel. <see cref="BatchViewModel.Done"/> and <see cref="BatchViewModel.Total"/> count files;
/// <see cref="BatchViewModel.Headline"/> is its report once it ended, and <see cref="BatchViewModel.Report"/> stays null.
/// </summary>
public sealed partial class ExportBatchViewModel : BatchViewModel
{
    public ExportBatchViewModel(
        long batchId, string target, Func<long, Task> cancel, Func<BatchViewModel, Task> dismiss, Func<string, Task> openFolder)
        : base(batchId, cancel, dismiss)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(openFolder);
        Target = target;
        OpenFolderCommand = new AsyncRelayCommand(() => openFolder(Target));
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ProgressText)) OnPropertyChanged(nameof(RunningText));
        };
    }

    public string Target { get; }

    /// <summary>The target folder's own name; a drive's root keeps its path.</summary>
    public string TargetName => System.IO.Path.GetFileName(Target.TrimEnd('/', '\\')) is { Length: > 0 } name ? NameText.Of(name) : Target;

    public IAsyncRelayCommand OpenFolderCommand { get; }

    /// <summary>"Exporting 120 of 3,000"; before the names are planned, that it is being prepared.</summary>
    public string RunningText => Total == 0
        ? Strings.ExportPreparing
        : string.Format(CultureInfo.CurrentCulture, Strings.ExportRunning, Done, Total);

    /// <summary>Why nothing is being written: paused, or waiting for its turn.</summary>
    [ObservableProperty]
    public partial string? StateText { get; set; }

    /// <summary>All problem files, of which <see cref="BatchViewModel.Problems"/> holds the first.</summary>
    public int ProblemCount { get; set; }

    /// <summary>"and 20 more", or null.</summary>
    public string? MoreProblems => ProblemCount > Problems.Count
        ? string.Format(CultureInfo.CurrentCulture, Strings.ExportMoreProblems, ProblemCount - Problems.Count)
        : null;

    public override string ProblemsHeader => string.Format(CultureInfo.CurrentCulture, Strings.JobsProblemsHeader, ProblemCount);

    /// <summary>What the toast says at the end.</summary>
    internal string? Toast { get; set; }
}
