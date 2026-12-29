using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;

namespace Curio.App.Views;

/// <summary>
/// Gives a text, or a dot (a <see cref="Border"/>), the colour of a tag group: <c>Key</c> is a
/// <see cref="Curio.Core.Tags.TagPalette"/> name, drawn with the theme's token for it. The group's name must stand beside
/// it too: colour is never the only sign. It gives way to a pack's style that says otherwise.
/// </summary>
public static class TagColor
{
    public static readonly AttachedProperty<string?> KeyProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("Key", typeof(TagColor));

    private static readonly AttachedProperty<IDisposable?> BindingProperty =
        AvaloniaProperty.RegisterAttached<Control, IDisposable?>("Binding", typeof(TagColor));

    static TagColor() => KeyProperty.Changed.AddClassHandler<Control>((control, e) =>
    {
        control.GetValue(BindingProperty)?.Dispose();
        var property = control switch
        {
            TextBlock => TextBlock.ForegroundProperty,
            Border => Border.BackgroundProperty,
            _ => (AvaloniaProperty?)null,
        };
        control.SetValue(BindingProperty, property is not null && e.NewValue is string { Length: > 0 } name
            ? control.Bind(property, control.GetResourceObservable($"Tag{char.ToUpperInvariant(name[0])}{name[1..]}Brush"),
                BindingPriority.Style)
            : null);
    });

    public static string? GetKey(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);
        return control.GetValue(KeyProperty);
    }

    public static void SetKey(Control control, string? value)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.SetValue(KeyProperty, value);
    }
}
