using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace Curio.App.Controls;

/// <summary>
/// The keyboard's outline around a control. It lies outside the control's bounds, where the adorner layer's clip would cut
/// all of it (a templated control clips to itself), so it is not clipped; instead it is hidden while its control is
/// scrolled out of sight.
/// </summary>
public sealed class FocusOutline : Border
{
    private Layoutable? _adorned;

    public FocusOutline() => AdornerLayer.SetIsClipEnabled(this, false);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _adorned = AdornerLayer.GetAdornedElement(this) as Layoutable;
        if (_adorned is not null) _adorned.EffectiveViewportChanged += OnViewportChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_adorned is not null) _adorned.EffectiveViewportChanged -= OnViewportChanged;
        _adorned = null;
        IsVisible = true;
        base.OnDetachedFromVisualTree(e);
    }

    // The viewport is in the control's own coordinates. Gone with the control's middle.
    private void OnViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (_adorned is { } adorned) IsVisible = e.EffectiveViewport.Contains(new Rect(adorned.Bounds.Size).Center);
    }
}
