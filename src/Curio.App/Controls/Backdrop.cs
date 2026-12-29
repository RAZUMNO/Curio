using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Curio.App.Controls;

/// <summary>
/// What lies behind the panes of the library page, or behind a page outside the library. The theme draws it
/// (<c>BackdropTemplate</c>). Decoration only.
/// </summary>
public sealed class Backdrop : TemplatedControl
{
    public static readonly StyledProperty<bool> ArtProperty = AvaloniaProperty.Register<Backdrop, bool>(nameof(Art), true);
    public static readonly StyledProperty<bool> OutsideProperty = AvaloniaProperty.Register<Backdrop, bool>(nameof(Outside));

    public Backdrop()
    {
        IsHitTestVisible = false;
        UpdateClasses();
    }

    /// <summary>The window has room for the big pictures.</summary>
    public bool Art
    {
        get => GetValue(ArtProperty);
        set => SetValue(ArtProperty, value);
    }

    /// <summary>On the Start or the Opening page.</summary>
    public bool Outside
    {
        get => GetValue(OutsideProperty);
        set => SetValue(OutsideProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ArtProperty || change.Property == OutsideProperty) UpdateClasses();
    }

    private void UpdateClasses()
    {
        PseudoClasses.Set(":plain", !Art);
        PseudoClasses.Set(":outside", Outside);
    }
}
