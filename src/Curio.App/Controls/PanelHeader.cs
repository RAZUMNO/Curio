using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;

namespace Curio.App.Controls;

/// <summary>
/// The heading of Jobs, Review and Check: the way back to the file's information, the panel's name and, as its content,
/// the panel's one general action.
/// </summary>
public sealed class PanelHeader : ContentControl
{
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<PanelHeader, string?>(nameof(Title));

    /// <summary>The back button was pressed; <see cref="ByKeyboard"/> of the arguments says how.</summary>
    public static readonly RoutedEvent<BackEventArgs> BackEvent =
        RoutedEvent.Register<PanelHeader, BackEventArgs>("Back", RoutingStrategies.Bubble);

    private Button? _back;

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (_back is not null) _back.Click -= OnBack;
        _back = e.NameScope.Find<Button>("PART_Back");
        if (_back is not null) _back.Click += OnBack;
    }

    private void OnBack(object? sender, RoutedEventArgs e) =>
        RaiseEvent(new BackEventArgs { RoutedEvent = BackEvent, ByKeyboard = _back!.Classes.Contains(":focus-visible") });
}

public sealed class BackEventArgs : RoutedEventArgs
{
    public bool ByKeyboard { get; init; }
}
