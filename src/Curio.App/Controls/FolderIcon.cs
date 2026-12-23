using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Imaging;

namespace Curio.App.Controls;

/// <summary>A folder as the theme draws it, with a cover picture sticking out; empty without one. Decoration: the row names
/// the folder.</summary>
public sealed class FolderIcon : TemplatedControl
{
    public static readonly StyledProperty<Bitmap?> CoverProperty = AvaloniaProperty.Register<FolderIcon, Bitmap?>(nameof(Cover));
    public static readonly StyledProperty<bool> IsSmartProperty = AvaloniaProperty.Register<FolderIcon, bool>(nameof(IsSmart));

    public FolderIcon() => UpdateClasses();

    public Bitmap? Cover
    {
        get => GetValue(CoverProperty);
        set => SetValue(CoverProperty, value);
    }

    /// <summary>A smart folder, which the theme draws in another shape.</summary>
    public bool IsSmart
    {
        get => GetValue(IsSmartProperty);
        set => SetValue(IsSmartProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CoverProperty || change.Property == IsSmartProperty) UpdateClasses();
    }

    private void UpdateClasses()
    {
        PseudoClasses.Set(":cover", Cover is not null);
        PseudoClasses.Set(":smart", IsSmart);
    }
}
