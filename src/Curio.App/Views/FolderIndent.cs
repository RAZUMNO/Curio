using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace Curio.App.Views;

/// <summary>A folder's depth as the width of the gap before it; very deep folders stop moving right.</summary>
public sealed class FolderIndent : IValueConverter
{
    private const int Deepest = 12;

    public static FolderIndent Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int depth && Application.Current is { } app && app.TryGetResource("FolderIndent", null, out var step) && step is double width
            ? Math.Min(depth, Deepest) * width
            : 0d;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
