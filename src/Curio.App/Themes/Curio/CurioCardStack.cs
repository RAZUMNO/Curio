using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Curio.App.Themes.Curio;

/// <summary>Up to three pictures as cards, one on another and slightly fanned; the first lies on top and straight.</summary>
public sealed class CurioCardStack : Control
{
    private const double Edge = 4;      // the card round its picture
    private const double Tilt = 7;      // degrees
    private const double Slide = 26;

    public static readonly StyledProperty<IReadOnlyList<Bitmap>?> CardsProperty =
        AvaloniaProperty.Register<CurioCardStack, IReadOnlyList<Bitmap>?>(nameof(Cards));

    public static readonly StyledProperty<IBrush?> PaperProperty =
        AvaloniaProperty.Register<CurioCardStack, IBrush?>(nameof(Paper));

    public static readonly StyledProperty<BoxShadows> ShadowProperty =
        AvaloniaProperty.Register<CurioCardStack, BoxShadows>(nameof(Shadow));

    static CurioCardStack() => AffectsRender<CurioCardStack>(CardsProperty, PaperProperty, ShadowProperty);

    public IReadOnlyList<Bitmap>? Cards
    {
        get => GetValue(CardsProperty);
        set => SetValue(CardsProperty, value);
    }

    public IBrush? Paper
    {
        get => GetValue(PaperProperty);
        set => SetValue(PaperProperty, value);
    }

    public BoxShadows Shadow
    {
        get => GetValue(ShadowProperty);
        set => SetValue(ShadowProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Cards is not { Count: > 0 } cards || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var centre = new Point(Bounds.Width / 2, Bounds.Height / 2);
        // Room for the tilted corners: the picture's box is smaller than the control.
        var room = new Size(Math.Min(Bounds.Width * 0.6, Bounds.Height), Bounds.Height * 0.84);
        for (var i = cards.Count - 1; i >= 0; i--)
        {
            var side = i == 0 ? 0 : i == 1 ? -1 : 1;
            var source = cards[i].Size;
            var scale = Math.Min((room.Width - 2 * Edge) / source.Width, (room.Height - 2 * Edge) / source.Height);
            var picture = source * scale;
            var at = new Rect(-picture.Width / 2, -picture.Height / 2, picture.Width, picture.Height);
            var turn = Matrix.CreateRotation(Math.PI / 180 * Tilt * side)
                * Matrix.CreateTranslation(centre.X + Slide * side, centre.Y);
            using (context.PushTransform(turn))
            {
                context.DrawRectangle(Paper, null, new RoundedRect(at.Inflate(Edge), Edge), Shadow);
                context.DrawImage(cards[i], new Rect(source), at);
            }
        }
    }
}
