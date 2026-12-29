using Avalonia;
using Avalonia.Controls;

namespace Curio.App.Views;

/// <summary>
/// The folders and smart folders, and under them a reminder of the keys, which gives way when the folders would get too
/// little room.
/// </summary>
public partial class Sidebar : UserControl
{
    private double _keysHeight;

    public Sidebar()
    {
        InitializeComponent();
        SizeChanged += (_, _) => FitKeys();
        KeysArea.PropertyChanged += OnKeysChanged;
        Keys.PropertyChanged += OnKeysChanged;
    }

    /// <summary>Whether the keys at the bottom show.</summary>
    public bool KeysShown => KeysArea.IsVisible && Keys.IsVisible;

    public event Action? KeysShownChanged;

    private void OnKeysChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty) KeysShownChanged?.Invoke();
    }

    private void FitKeys()
    {
        if (Keys.IsVisible && Keys.DesiredSize.Height > 0) _keysHeight = Keys.DesiredSize.Height;
        Keys.IsVisible = Bounds.Height - Metric("SidebarHeadingHeight") - _keysHeight >= Metric("SidebarFoldersMinHeight");
    }

    private double Metric(string key) => this.TryFindResource(key, out var value) && value is double d ? d : 0;
}
