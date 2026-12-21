namespace Curio.App.ViewModels;

/// <summary>One chip under the search box: the term as typed and, when it cannot be searched, why.</summary>
public sealed record ChipViewModel(string Text, string? ErrorText)
{
    public bool HasError => ErrorText is not null;
}
