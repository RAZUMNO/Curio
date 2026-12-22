using System.Windows.Input;

namespace Curio.App.ViewModels;

/// <summary>
/// One chip under the search box: the term as typed and, when it cannot be searched, why; or, for a tag that does not
/// exist, what to say instead and how to fix it.
/// </summary>
public sealed record ChipViewModel(string Text, string? ErrorText, string? WarningText = null, ICommand? FixCommand = null)
{
    public bool HasError => ErrorText is not null;

    public bool HasWarning => WarningText is not null;

    public bool CanFix => FixCommand is not null;

    public bool CannotFix => !CanFix;

    public string Shown => WarningText ?? Text;

    /// <summary>The error, or the term as typed, which a warning stands in place of.</summary>
    public string? Tip => ErrorText ?? (HasWarning ? Text : null);
}
