using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.Core.Import;

namespace Curio.App.ViewModels;

/// <summary>One file of a finished batch that the user should look at; <see cref="Review"/> is set for held files.</summary>
public sealed record ReportProblemRow(string Name, string Text, bool CanReview)
{
    public ICommand? Review { get; init; }

    /// <summary>What a screen reader says for the row.</summary>
    public string AccessibleName => $"{Name}. {Text}";
}

/// <summary>
/// One import batch in the Jobs panel: its progress while it runs, its report once every job ended. An export's batch is an
/// <see cref="ExportBatchViewModel"/>.
/// </summary>
public partial class BatchViewModel : ObservableObject
{
    private readonly Func<long, Task> _cancel;
    private readonly Func<BatchViewModel, Task> _dismiss;

    public BatchViewModel(long batchId, Func<long, Task> cancel, Func<BatchViewModel, Task> dismiss)
    {
        ArgumentNullException.ThrowIfNull(cancel);
        ArgumentNullException.ThrowIfNull(dismiss);
        BatchId = batchId;
        _cancel = cancel;
        _dismiss = dismiss;
    }

    public long BatchId { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText), nameof(PercentText))]
    public partial int Done { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText), nameof(PercentText))]
    public partial int Total { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Running))]
    public partial bool Finished { get; set; }

    [ObservableProperty]
    public partial ImportReport? Report { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<string> Headline { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<string> KeptLines { get; set; } = [];

    /// <summary>The permanently deleted originals, when there are any: it stands out from <see cref="KeptLines"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning))]
    public partial string? Warning { get; set; }

    public bool HasWarning => Warning is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblems))]
    [NotifyPropertyChangedFor(nameof(ProblemsHeader))]
    public partial IReadOnlyList<ReportProblemRow> Problems { get; set; } = [];

    /// <summary>The list of problem files is open.</summary>
    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    public bool Running => !Finished;

    public string ProgressText => string.Format(CultureInfo.CurrentCulture, Strings.JobsProgress, Done, Total);

    /// <summary>"50 %", or null while there is nothing to count.</summary>
    public string? PercentText => Total > 0 ? ((double)Done / Total).ToString("P0", CultureInfo.CurrentCulture) : null;

    public bool HasProblems => Problems.Count > 0;

    public virtual string ProblemsHeader => string.Format(CultureInfo.CurrentCulture, Strings.JobsProblemsHeader, Problems.Count);

    [RelayCommand]
    private Task Cancel() => _cancel(BatchId);

    [RelayCommand]
    private Task Dismiss() => _dismiss(this);
}
