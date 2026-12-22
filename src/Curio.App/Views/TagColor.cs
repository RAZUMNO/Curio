using Avalonia;
using Avalonia.Controls;

namespace Curio.App.Views;

/// <summary>
/// Gives a text the colour of a tag group: <c>Key</c> is a <see cref="Curio.Core.Tags.TagPalette"/> name, drawn with the
/// theme's token for it. The group's name must be in the text too: colour is never the only sign.
/// </summary>
public static class TagColor
{
    public static readonly AttachedProperty<string?> KeyProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, string?>("Key", typeof(TagColor));

    private static readonly AttachedProperty<IDisposable?> BindingProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, IDisposable?>("Binding", typeof(TagColor));

    static TagColor() => KeyProperty.Changed.AddClassHandler<TextBlock>((text, e) =>
    {
        text.GetValue(BindingProperty)?.Dispose();
        text.SetValue(BindingProperty, e.NewValue is string { Length: > 0 } name
            ? text.Bind(TextBlock.ForegroundProperty,
                text.GetResourceObservable($"Tag{char.ToUpperInvariant(name[0])}{name[1..]}Brush"))
            : null);
    });

    public static string? GetKey(TextBlock text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.GetValue(KeyProperty);
    }

    public static void SetKey(TextBlock text, string? value)
    {
        ArgumentNullException.ThrowIfNull(text);
        text.SetValue(KeyProperty, value);
    }
}
