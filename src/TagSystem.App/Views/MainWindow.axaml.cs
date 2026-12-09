using Avalonia;
using Avalonia.Controls;

namespace TagSystem.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        UpdateBackdropClass();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ActualTransparencyLevelProperty)
        {
            UpdateBackdropClass();
        }
    }

    // Mica exists only on Windows 11; everywhere else the solid token brushes stay.
    private void UpdateBackdropClass() =>
        Classes.Set("mica", ActualTransparencyLevel == WindowTransparencyLevel.Mica);
}
