using Avalonia;
using Avalonia.Controls;

namespace Curio.App.Controls;

/// <summary>What stands where there is nothing to show: an icon, a title, a line of text and, as its content, buttons.</summary>
public sealed class EmptyNote : ContentControl
{
    public static readonly StyledProperty<string?> IconKeyProperty = AvaloniaProperty.Register<EmptyNote, string?>(nameof(IconKey));
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<EmptyNote, string?>(nameof(Title));
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<EmptyNote, string?>(nameof(Text));

    /// <summary>A key of <see cref="Themes.TokenKeys.Icons"/>.</summary>
    public string? IconKey
    {
        get => GetValue(IconKeyProperty);
        set => SetValue(IconKeyProperty, value);
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }
}
