using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Curio.Core.Tags;

namespace Curio.App.Controls;

/// <summary>
/// A tag as a chip: its group's dot, its name and number, and a button to add it and one to remove it where there are
/// commands for them. The menu and the tooltip are whoever puts it on screen's to give.
/// </summary>
public sealed class TagChip : TemplatedControl
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<TagChip, string?>(nameof(Text));
    public static readonly StyledProperty<string?> ColorKeyProperty = AvaloniaProperty.Register<TagChip, string?>(nameof(ColorKey));
    public static readonly StyledProperty<string?> CountTextProperty = AvaloniaProperty.Register<TagChip, string?>(nameof(CountText));
    public static readonly StyledProperty<bool> IsImpliedProperty = AvaloniaProperty.Register<TagChip, bool>(nameof(IsImplied));
    public static readonly StyledProperty<ICommand?> CommandProperty = AvaloniaProperty.Register<TagChip, ICommand?>(nameof(Command));
    public static readonly StyledProperty<ICommand?> AddCommandProperty =
        AvaloniaProperty.Register<TagChip, ICommand?>(nameof(AddCommand));
    public static readonly StyledProperty<string?> AddNameProperty = AvaloniaProperty.Register<TagChip, string?>(nameof(AddName));
    public static readonly StyledProperty<ICommand?> RemoveCommandProperty =
        AvaloniaProperty.Register<TagChip, ICommand?>(nameof(RemoveCommand));
    public static readonly StyledProperty<string?> RemoveNameProperty =
        AvaloniaProperty.Register<TagChip, string?>(nameof(RemoveName));

    public static readonly StyledProperty<string?> AccessibleNameProperty =
        AvaloniaProperty.Register<TagChip, string?>(nameof(AccessibleName));

    public static readonly DirectProperty<TagChip, string> NameTextProperty =
        AvaloniaProperty.RegisterDirect<TagChip, string>(nameof(NameText), o => o.NameText);

    public static readonly StyledProperty<IBrush?> DotBrushProperty = AvaloniaProperty.Register<TagChip, IBrush?>(nameof(DotBrush));

    private string _nameText = "";

    public TagChip() => UpdateColor();

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>A <see cref="TagPalette"/> name; anything else is grey.</summary>
    public string? ColorKey
    {
        get => GetValue(ColorKeyProperty);
        set => SetValue(ColorKeyProperty, value);
    }

    public string? CountText
    {
        get => GetValue(CountTextProperty);
        set => SetValue(CountTextProperty, value);
    }

    /// <summary>Only a rule adds the tag: the chip is dimmed.</summary>
    public bool IsImplied
    {
        get => GetValue(IsImpliedProperty);
        set => SetValue(IsImpliedProperty, value);
    }

    /// <summary>What pressing the name does.</summary>
    public ICommand? Command
    {
        get => GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public ICommand? AddCommand
    {
        get => GetValue(AddCommandProperty);
        set => SetValue(AddCommandProperty, value);
    }

    public string? AddName
    {
        get => GetValue(AddNameProperty);
        set => SetValue(AddNameProperty, value);
    }

    public ICommand? RemoveCommand
    {
        get => GetValue(RemoveCommandProperty);
        set => SetValue(RemoveCommandProperty, value);
    }

    public string? RemoveName
    {
        get => GetValue(RemoveNameProperty);
        set => SetValue(RemoveNameProperty, value);
    }

    /// <summary>What a screen reader is told instead of the name and number.</summary>
    public string? AccessibleName
    {
        get => GetValue(AccessibleNameProperty);
        set => SetValue(AccessibleNameProperty, value);
    }

    /// <summary>The group's colour, by <see cref="ColorKey"/>.</summary>
    public IBrush? DotBrush => GetValue(DotBrushProperty);

    /// <summary><see cref="AccessibleName"/>, else the name and the number in one.</summary>
    public string NameText
    {
        get => _nameText;
        private set => SetAndRaise(NameTextProperty, ref _nameText, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ColorKeyProperty) UpdateColor();
        else if (change.Property == IsImpliedProperty) PseudoClasses.Set(":implied", IsImplied);
        else if (change.Property == TextProperty || change.Property == CountTextProperty || change.Property == AccessibleNameProperty)
            NameText = AccessibleName ?? (string.IsNullOrEmpty(CountText) ? Text ?? "" : $"{Text} {CountText}");
    }

    private void UpdateColor()
    {
        var key = ColorKey is { } name && TagPalette.Names.Contains(name) ? name : "grey";
        this[!DotBrushProperty] = new DynamicResourceExtension($"Tag{char.ToUpperInvariant(key[0])}{key[1..]}Brush");
    }
}
