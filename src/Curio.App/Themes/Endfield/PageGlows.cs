using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace Curio.App.Themes.Endfield;

/// <summary>
/// The page's gradient, its three glows and the sidebar's veil, drawn with Skia's dithering: less than one level of fine
/// noise before the colours are rounded, without which these slow gradients show as bands on a dark, even screen. Avalonia's
/// gradient brushes have none. A graphics card draws the gradients at each paint; where the processor draws, a
/// <see cref="SoftwarePage"/> does it from a small grid, the only thing held, until the control leaves the window.
/// Decoration: no hit test, no automation peer.
/// </summary>
public sealed class PageGlows : Control
{
    public static readonly StyledProperty<Color> TopProperty = AvaloniaProperty.Register<PageGlows, Color>(nameof(Top));
    public static readonly StyledProperty<Color> FootProperty = AvaloniaProperty.Register<PageGlows, Color>(nameof(Foot));
    public static readonly StyledProperty<Color> LeftProperty = AvaloniaProperty.Register<PageGlows, Color>(nameof(Left));
    public static readonly StyledProperty<Color> LeftEndProperty = AvaloniaProperty.Register<PageGlows, Color>(nameof(LeftEnd));
    public static readonly StyledProperty<Color> MidProperty = AvaloniaProperty.Register<PageGlows, Color>(nameof(Mid));
    public static readonly StyledProperty<Color> LowProperty = AvaloniaProperty.Register<PageGlows, Color>(nameof(Low));
    public static readonly StyledProperty<Color> EndProperty = AvaloniaProperty.Register<PageGlows, Color>(nameof(End));
    public static readonly StyledProperty<IBrush?> VeilProperty = AvaloniaProperty.Register<PageGlows, IBrush?>(nameof(Veil));

    static PageGlows() => AffectsRender<PageGlows>(TopProperty, FootProperty, LeftProperty, LeftEndProperty, MidProperty,
        LowProperty, EndProperty, VeilProperty);

    private readonly SoftwarePage _software = new();

    public PageGlows() => IsHitTestVisible = false;

    /// <summary>Test seam.</summary>
    internal SoftwarePage Software => _software;

    /// <summary>Test seam: draws as for a graphics card, which headless tests have none of.</summary>
    internal bool Direct { get; set; }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _software.Release();
    }

    public Color Top
    {
        get => GetValue(TopProperty);
        set => SetValue(TopProperty, value);
    }

    public Color Foot
    {
        get => GetValue(FootProperty);
        set => SetValue(FootProperty, value);
    }

    /// <summary>The glow at the lower left, and what it runs out to.</summary>
    public Color Left
    {
        get => GetValue(LeftProperty);
        set => SetValue(LeftProperty, value);
    }

    public Color LeftEnd
    {
        get => GetValue(LeftEndProperty);
        set => SetValue(LeftEndProperty, value);
    }

    /// <summary>The glows at the upper right of the middle and at the foot, and what both run out to.</summary>
    public Color Mid
    {
        get => GetValue(MidProperty);
        set => SetValue(MidProperty, value);
    }

    public Color Low
    {
        get => GetValue(LowProperty);
        set => SetValue(LowProperty, value);
    }

    public Color End
    {
        get => GetValue(EndProperty);
        set => SetValue(EndProperty, value);
    }

    /// <summary>The sidebar's veil: a gradient across, from the control's left.</summary>
    public IBrush? Veil
    {
        get => GetValue(VeilProperty);
        set => SetValue(VeilProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var veil = Veil is ILinearGradientBrush across
            ? (across.GradientStops.Select(s => Skia(s.Color)).ToArray(),
                across.GradientStops.Select(s => (float)s.Offset).ToArray(), (float)across.EndPoint.Point.X)
            : default;
        context.Custom(new Gradients(new Rect(Bounds.Size), Skia(Top), Skia(Foot),
            // Placed as drawn in a window 1440 x 900, whose upper 116 the header covers.
            [
                new(Skia(Left), Skia(LeftEnd), 0.04f, 0.793f, 760, 420),
                new(Skia(Mid), Skia(End), 0.66f, 0.17f, 900, 460),
                new(Skia(Low), Skia(End), 0.4f, 1.046f, 700, 380),
            ], veil, Direct ? null : _software));
    }

    private static SKColor Skia(Color c) => new(c.R, c.G, c.B, c.A);

    private readonly record struct Glow(SKColor From, SKColor To, float X, float Y, float RadiusX, float RadiusY);

    private sealed class Gradients(Rect bounds, SKColor top, SKColor foot, Glow[] glows,
        (SKColor[]? Colors, float[]? Offsets, float Width) veil, SoftwarePage? software) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;

        public bool HitTest(Point p) => false;

        public bool Equals(ICustomDrawOperation? other) => false;

        public void Dispose()
        {
        }

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            var (width, height) = ((float)bounds.Width, (float)bounds.Height);
            var page = SKRect.Create(width, height);
            if (lease.GrContext is null && software is not null && software.TryPaint(lease.SkCanvas, width, height, Shades(),
                    canvas => Draw(canvas, null, dither: false))) return;
            Draw(lease.SkCanvas, page, dither: true);
        }

        // All that the page's colours depend on besides its size.
        private int[] Shades() =>
        [
            (int)(uint)top, (int)(uint)foot,
            .. glows.SelectMany(g => new[] { (int)(uint)g.From, (int)(uint)g.To }),
            .. (veil.Colors ?? []).Select(c => (int)(uint)c),
            .. (veil.Offsets ?? []).Select(BitConverter.SingleToInt32Bits),
            BitConverter.SingleToInt32Bits(veil.Width),
        ];

        /// <summary>The gradients, over <paramref name="area"/> or, without one, over all of the canvas.</summary>
        private void Draw(SKCanvas canvas, SKRect? area, bool dither)
        {
            var (width, height) = ((float)bounds.Width, (float)bounds.Height);

            void Fill(SKShader shader)
            {
                using (shader)
                {
                    using var paint = new SKPaint { Shader = shader, IsDither = dither };
                    if (area is { } rect) canvas.DrawRect(rect, paint);
                    else canvas.DrawPaint(paint);
                }
            }

            Fill(SKShader.CreateLinearGradient(new SKPoint(0, -0.148f * height), new SKPoint(0, height), [top, foot],
                SKShaderTileMode.Clamp));
            foreach (var glow in glows)
            {
                var centre = new SKPoint(glow.X * width, glow.Y * height);
                Fill(SKShader.CreateRadialGradient(centre, glow.RadiusX, [glow.From, glow.To], [0, 0.72f],
                    SKShaderTileMode.Clamp, SKMatrix.CreateScale(1, glow.RadiusY / glow.RadiusX, centre.X, centre.Y)));
            }

            if (veil.Colors is { } colors)
                Fill(SKShader.CreateLinearGradient(default, new SKPoint(veil.Width, 0), colors, veil.Offsets, SKShaderTileMode.Clamp));
        }
    }
}
