namespace Curio.App.ViewModels;

/// <summary>What the name dialog shows and does: a tag's (<see cref="TagNameDialogViewModel"/>) or a folder's.</summary>
public interface INameDialogViewModel : ITagSuggestionList
{
    string Title { get; }

    string Prompt { get; }

    /// <summary>The box's placeholder and name.</summary>
    string InputName { get; }

    string Text { get; set; }

    /// <summary>Where the part a rename usually changes starts.</summary>
    int NameStart { get; }

    bool CanKeepSynonym { get; }

    bool KeepSynonym { get; set; }

    string? Notice { get; }

    bool HasNotice { get; }

    string? Error { get; }

    bool HasError { get; }

    string ConfirmText { get; }

    bool IsMerge { get; }

    /// <summary>False while what the text stands for is being read, so that what Enter will do is not known.</summary>
    bool IsKnown { get; }

    bool IsBusy { get; }

    bool CanPress { get; }

    bool IsWaiting { get; }

    bool CanCancel { get; }

    bool IsClosed { get; }

    string? Announcement { get; }

    new int SelectedIndex { get; set; }

    /// <summary>The window is to close: true when the change was made.</summary>
    event Action<bool>? Closed;

    bool Next();

    bool Previous();

    Task ConfirmAsync(bool byEnter);

    void Cancel();

    void Dismiss();
}
