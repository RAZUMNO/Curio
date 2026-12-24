using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>Tells which rows of a sidebar list can be seen: not all that it has realized, only those in the viewport.</summary>
internal static class OnScreenRows
{
    /// <summary>Reports for as long as the list lives, after the layout that changed them.</summary>
    public static void Follow(ListBox list, Action<IReadOnlyList<SidebarRowViewModel>> report)
    {
        Rect seen = default;
        var queued = false;
        SidebarRowViewModel[] last = [];

        void Report()
        {
            queued = false;
            SidebarRowViewModel[] rows =
            [
                .. list.GetRealizedContainers()
                    .Where(c => c.IsVisible && c.TranslatePoint(default, list) is { } at && new Rect(at, c.Bounds.Size).Intersects(seen))
                    .Select(c => c.DataContext).OfType<SidebarRowViewModel>(),
            ];
            if (!rows.SequenceEqual(last)) report(last = rows);
        }

        void Queue()
        {
            if (queued) return;
            queued = true;
            Dispatcher.UIThread.Post(Report, DispatcherPriority.Loaded);
        }

        list.EffectiveViewportChanged += (_, e) =>
        {
            seen = e.EffectiveViewport;
            Queue();
        };
        list.ContainerPrepared += (_, _) => Queue();
        list.ContainerClearing += (_, _) => Queue();
        list.ContainerIndexChanged += (_, _) => Queue();
    }
}
