using Avalonia.Controls;
using Curio.App.Controls;

namespace Curio.App.Views;

/// <summary>
/// A page outside the library in a low window (under <see cref="Low"/>, as the library page): the page has the class
/// <c>low</c> and its backdrop leaves out the big pictures.
/// </summary>
internal static class WindowHeight
{
    private const double Low = 700;

    public static void Follow(UserControl page, Backdrop backdrop) => page.SizeChanged += (_, _) =>
    {
        var low = (TopLevel.GetTopLevel(page)?.ClientSize.Height ?? page.Bounds.Height) < Low;
        page.Classes.Set("low", low);
        backdrop.Art = !low;
    };
}
