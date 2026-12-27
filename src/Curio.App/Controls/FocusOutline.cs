using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Curio.App.Controls;

/// <summary>
/// The keyboard's outline around a control, drawn by its child. It lies outside the control's bounds, where the adorner
/// layer's clip would cut all of it (a templated control clips to itself), so it is not clipped by that. Where the control
/// is cut by a viewport, the child is clipped to that viewport, so that no outline lies over what is beside it. The clip
/// is the child's: the layer resets the one of its adorner.
/// </summary>
public sealed class FocusOutline : Decorator
{
    public static readonly StyledProperty<bool> AroundTemplatedParentProperty =
        AvaloniaProperty.Register<FocusOutline, bool>(nameof(AroundTemplatedParent));

    private Layoutable? _adorned;
    private Rect? _viewport;   // in the control's own coordinates

    public FocusOutline() => AdornerLayer.SetIsClipEnabled(this, false);

    /// <summary>
    /// The outline lies around the control whose template holds the focused one, not around that part alone (a tag chip,
    /// for its name).
    /// </summary>
    public bool AroundTemplatedParent
    {
        get => GetValue(AroundTemplatedParentProperty);
        set => SetValue(AroundTemplatedParentProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // The adorner layer was told the focused control; it follows a change.
        if (AroundTemplatedParent && AdornerLayer.GetAdornedElement(this) is Control { TemplatedParent: Visual owner })
            AdornerLayer.SetAdornedElement(this, owner);
        _adorned = AdornerLayer.GetAdornedElement(this) as Layoutable;
        if (_adorned is not null) _adorned.EffectiveViewportChanged += OnViewportChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_adorned is not null) _adorned.EffectiveViewportChanged -= OnViewportChanged;
        _adorned = null;
        _viewport = null;
        IsVisible = true;
        if (Child is { } child) child.Clip = null;
        base.OnDetachedFromVisualTree(e);
    }

    // The control may change its size in an unchanged viewport.
    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        Cut();
        return size;
    }

    private void OnViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        _viewport = e.EffectiveViewport;
        Cut();
    }

    private void Cut()
    {
        if (_adorned is not { } adorned || _viewport is not { } view || Child is not { } child) return;
        var (width, height) = (adorned.Bounds.Width, adorned.Bounds.Height);
        // Nothing of the control is seen: no outline either.
        IsVisible = view.Width > 0 && view.Height > 0 && view.Intersects(new Rect(adorned.Bounds.Size));
        var (cutLeft, cutTop) = (view.X > 0, view.Y > 0);
        var (cutRight, cutBottom) = (view.Right < width, view.Bottom < height);
        if (!IsVisible || !(cutLeft || cutTop || cutRight || cutBottom))
        {
            child.Clip = null;
            return;
        }

        // Grown, on the sides where the control is whole, by what the outline reaches past it (the negative margin).
        var left = cutLeft ? view.X : Margin.Left;
        var top = cutTop ? view.Y : Margin.Top;
        var right = cutRight ? view.Right : width - Margin.Right;
        var bottom = cutBottom ? view.Bottom : height - Margin.Bottom;
        child.Clip = new RectangleGeometry(new Rect(left - Margin.Left, top - Margin.Top, right - left, bottom - top));
    }
}
