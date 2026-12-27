using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Curio.App.Services;
using Curio.App.ViewModels;

namespace Curio.App.Controls;

/// <summary>
/// The message of a <see cref="ToastHostViewModel"/>: a filled strip with a thick mark, its actions as links and a close
/// button. Nothing on it takes the keyboard focus. A new message slides in, unless Windows' animations are off.
/// </summary>
public partial class MessageStrip : UserControl
{
    private static readonly Animation SlideIn = new()
    {
        Duration = TimeSpan.FromMilliseconds(150),
        Easing = new CubicEaseOut(),
        Children =
        {
            Frame(0, opacity: 0, y: -8),
            Frame(1, opacity: 1, y: 0),
        },
    };

    private ToastHostViewModel? _host;

    public MessageStrip() => InitializeComponent();

    /// <summary>Test seam: whether anything may move.</summary>
    internal Func<bool> Animations { get; set; } = AnimationSettings.AnimationsEnabled;

    /// <summary>The narrowest the strip holds its message in one line, as of its last measure; 0 without one.</summary>
    internal double LeastWidth => Strip.IsVisible
        ? Parts.LeastWidth + Strip.Padding.Left + Strip.Padding.Right + Strip.BorderThickness.Left + Strip.BorderThickness.Right
        : 0;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (VisualRoot is not null) Follow(DataContext as ToastHostViewModel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Follow(DataContext as ToastHostViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Follow(null);   // the shell's host lives longer than a page
        base.OnDetachedFromVisualTree(e);
    }

    private static KeyFrame Frame(double cue, double opacity, double y) => new()
    {
        Cue = new Cue(cue),
        Setters = { new Setter(OpacityProperty, opacity), new Setter(TranslateTransform.YProperty, y) },
    };

    private void Follow(ToastHostViewModel? host)
    {
        if (ReferenceEquals(_host, host)) return;
        if (_host is not null) _host.PropertyChanged -= OnHostChanged;
        _host = host;
        if (_host is not null) _host.PropertyChanged += OnHostChanged;
    }

    private void OnHostChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ToastHostViewModel.Current) || _host?.Current is null) return;
        if (IsEffectivelyVisible && Animations()) _ = SlideIn.RunAsync(Strip);
    }
}
