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

    public static readonly StyledProperty<IReadOnlyList<Rect>?> WordsProperty =
        AvaloniaProperty.Register<Backdrop, IReadOnlyList<Rect>?>(nameof(Words));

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

    /// <summary>Where words stand on it, in its coordinates, so that a theme can keep its picture clear of them.</summary>
    public IReadOnlyList<Rect>? Words
    {
        get => GetValue(WordsProperty);
        set => SetValue(WordsProperty, value);
    }

    /// <summary>Keeps <see cref="Words"/> at what <paramref name="column"/> shows.</summary>
    internal void FollowWords(Control column) => column.LayoutUpdated += (_, _) =>
    {
        var now = WordRects.Of(column, this);
        if (Words is not { } before || !before.SequenceEqual(now)) Words = now;
    };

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
