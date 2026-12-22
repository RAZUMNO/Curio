using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Curio.App.Resources;

namespace Curio.App.ViewModels;

/// <summary>
/// A folder's name, asked in the dialog that names tags. It only asks; <see cref="Apply"/> makes the change, and the dialog
/// closes when that succeeded. A refusal stays in the dialog. UI thread only.
/// </summary>
public sealed partial class FolderNameViewModel(string title, string prompt, string confirmText, string text = "")
    : ObservableObject, INameDialogViewModel
{
    private readonly CancellationTokenSource _closing = new();

    public string Title { get; } = title;

    public string Prompt { get; } = prompt;

    public string InputName => Strings.FoldersNameBox;

    public string ConfirmText { get; } = confirmText;

    [ObservableProperty]
    public partial string Text { get; set; } = text;

    public int NameStart => 0;

    public bool CanKeepSynonym => false;

    public bool KeepSynonym { get; set; }

    public string? Notice => null;

    public bool HasNotice => false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => Error is not null;

    public bool IsMerge => false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPress), nameof(CanCancel))]
    public partial bool IsBusy { get; private set; }

    public bool CanPress => !IsBusy;

    public bool IsWaiting => false;

    public bool CanCancel => !IsBusy;

    public bool IsClosed { get; private set; }

    public string? Announcement => null;

    public ObservableCollection<TagSuggestionViewModel> Suggestions { get; } = [];

    public int SelectedIndex { get; set; } = -1;

    public event Action<bool>? Closed;

    /// <summary>Makes the change with the typed name: null when done, else what the dialog says.</summary>
    public Func<string, CancellationToken, Task<string?>> Apply { get; set; } = (_, _) => Task.FromResult<string?>(null);

    /// <summary>The change that was asked for.</summary>
    internal Task Running { get; private set; } = Task.CompletedTask;

    public bool Next() => false;

    public bool Previous() => false;

    public void Pick(int index)
    {
    }

    public void Cancel()
    {
        if (CanCancel) Close(false);
    }

    public void Dismiss() => Close(false);

    public Task ConfirmAsync(bool byEnter) => Running = IsBusy || IsClosed ? Task.CompletedTask : ApplyAsync();

    private async Task ApplyAsync()
    {
        IsBusy = true;
        try
        {
            var error = await Apply(Text, _closing.Token);
            if (IsClosed) return;
            if (error is null) Close(true);
            else Error = error;
        }
        catch (OperationCanceledException)
        {
            // closing
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Changing a folder failed: {e}");
            if (!IsClosed) Error = string.Format(CultureInfo.CurrentCulture, Strings.FoldersFailed, e.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnTextChanged(string value) => Error = null;

    private void Close(bool done)
    {
        if (IsClosed) return;
        IsClosed = true;
        _closing.Cancel();
        Closed?.Invoke(done);
    }
}
