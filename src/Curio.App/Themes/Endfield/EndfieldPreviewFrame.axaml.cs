using Avalonia;
using Avalonia.Controls;

namespace Curio.App.Themes.Endfield;

/// <summary>Endfield's preview frame. Its data context is the <see cref="ViewModels.PreviewViewModel"/>.</summary>
public partial class EndfieldPreviewFrame : UserControl
{
    // 28 % of the window's height, as drawn, within these.
    private const double Share = 0.28, Least = 190, Most = 250;

    private TopLevel? _window;

    public EndfieldPreviewFrame() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this);
        if (_window is null) return;
        _window.PropertyChanged += OnWindowChanged;
        Fit();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is not null) _window.PropertyChanged -= OnWindowChanged;
        _window = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TopLevel.ClientSizeProperty) Fit();
    }

    private void Fit() => Height = Math.Clamp(_window!.ClientSize.Height * Share, Least, Most);
}
