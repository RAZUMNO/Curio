# Grid Keeps Your Place on Resize: Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use beads-superpowers:subagent-driven-development (recommended) or beads-superpowers:executing-plans to implement this plan task-by-task. Each Task becomes a bead (`bd create -t task --parent <epic-id>`). Steps within tasks use checkbox (`- [ ]`) syntax for human readability.

**Goal:** When the grid's layout or height changes, `VirtualizingUniformGrid` keeps the user's place:
- at the top, it stays at the top;
- with the last row fully visible, it stays at the very end;
- otherwise, the top-left tile's row moves to the top of the viewport.

It remembers that place through a drag until the user scrolls. The rules are in the spec, `.internal/specs/2026-12-10-grid-resize-place-design.md`.

**Architecture:** All changes live in `src/TagSystem.App/Controls/VirtualizingUniformGrid.cs`. Today the grid anchors on a tile plus the fraction of its row scrolled past. That anchor becomes a `Place`: either the row of tile N at the top, or the end.
- `MeasureOverride` decides the place, from the old layout, when the width or the tile size changes.
- `OnEffectiveViewportChanged` decides it when only the viewport height changes.
- `LayoutUpdated` applies it, after the panel is arranged at its measured width, then records it.
- A user scroll, `ScrollIntoView`, or an item change that moves the remembered tile makes the grid forget it.

**Tech Stack:** C# / .NET SDK 10.0.405, Avalonia 12.2.1, xunit.v3 3.2.2 + Avalonia.Headless.XUnit.

**Beads:** M0 epic `ts-i9e`; brainstorm `ts-ioj`; stress-test `ts-o48`. The plan's epic is a child of `ts-i9e`, with `discovered-from` `ts-ioj`.

## Global Constraints

- Warnings are errors. No `NoWarn` and no `#pragma` suppressions. Non-test projects stay AOT-compatible: no reflection in `src/`. Tests may use reflection, as `FileGrid.ResizeLikeUser` already does.
- No user-visible text is added. If any were, it would go in `src/TagSystem.App/Resources/Strings.resx`.
- Resize tests go through `FileGrid.ResizeLikeUser` (the platform resize path), not `Window.Width`. Exception: the tests that need a resize to stay pending already set `Window.Width` on purpose.
- Before every commit, run `bash scripts/bd-save.sh` and then `git add .beads/`. Put the task's bead ID in the commit message. End the message with:
  ```
  Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>
  Claude-Session: (link removed)
  ```
- Never run `bd dolt push`. Push only to `claude/exciting-ritchie-va7irq`.
- Commands:
  - Build: `dotnet build`, which must show 0 warnings.
  - Resize tests: `dotnet test --filter "FullyQualifiedName~VirtualizingUniformGridResizeTests"`.
  - Gate: `dotnet test --filter "Category!=Performance"`.
  - On a fresh container, run `bash scripts/dotnet-setup.sh` first.
- Known Avalonia 12.2.1 behaviour (memory `avalonia12-gotchas`):
  - `EffectiveViewportChanged` fires mid-pass, while `ScrollViewer.Extent` is still old. Set the offset in `LayoutUpdated`.
  - The ScrollViewer re-applies an out-of-range requested offset when the extent grows, so clamp to `[0, Extent − Viewport]` yourself.
  - A measure from above does not invalidate arrange, and layout rounding can then skip the ScrollContentPresenter's arrange, leaving the extent stale. Task 1 (commit af9181e) added `FindAncestorOfType<ScrollContentPresenter>()?.InvalidateArrange()` in `MeasureOverride`, called when the desired size changes, and the regression test `Resizing_the_main_window_at_the_end_at_175_percent_stays_at_the_end`. Keep both.

## File Structure

- `src/TagSystem.App/Controls/VirtualizingUniformGrid.cs`: the panel. Tasks 1–3 change only its "keep the place" members:
  - fields `_layoutWidth`, `_layoutItemSize`, `_anchor`, `_settled`;
  - the head of `MeasureOverride`, `ScrollIntoView`, the tail of `OnItemsChanged` and `OnEffectiveViewportChanged`;
  - `KeepPlace` (renamed from `AnchorTopRow`), `ApplyPlace` (renamed from `ScrollToAnchor`), `RowTop` (replaces `AnchorTop`), `ClearAnchor`, `OnLayoutUpdated`;
  - a new nested `Place` record struct;
  - the class summary.
- `tests/TagSystem.App.Tests/VirtualizingUniformGridResizeTests.cs`: Task 1 rewrites the whole file. Tasks 2 and 3 add or replace tests in it.
- `tests/TagSystem.App.Tests/FileGrid.cs`: in Task 3, `ResizeLikeUser` gains an optional height.
- `docs/windows-smoke/M0.md`: Task 3 changes step 7.

---

### Task 1: Decide the place (top, end, top-left tile) and snap the tile's row to the top

**Files:**
- Modify: `src/TagSystem.App/Controls/VirtualizingUniformGrid.cs`
- Test: `tests/TagSystem.App.Tests/VirtualizingUniformGridResizeTests.cs` (rewrite)

**Interfaces:**
- Consumes:
  - `FileGrid.Show(IEnumerable source, bool withSearchBox = false, double width = 1280)`;
  - `FileGrid.ResizeLikeUser(double width)`, `FileGrid.ScrollTo(double y)`, `FileGrid.AssertOnScreen(ScrollViewer, Control)`;
  - `grid.Panel` (`VirtualizingUniformGrid`), with `Columns`, `CellSize`, `ItemWidth`, `ItemHeight`.
- Produces (private to the panel, used by Tasks 2–3):
  - `private readonly record struct Place(bool AtEnd, int Index)`, with `Place.End` and `Place.Tile(int index)`;
  - fields `Place? _anchor` (pending) and `(Place Place, double Top)? _settled` (remembered);
  - `private void KeepPlace(int count)`, which Task 3 changes to `KeepPlace(int count, bool reflow)`;
  - `private void ApplyPlace()`;
  - `private double RowTop(int index)`.

  Test helpers, used by Tasks 2–3:
  - `Resize(FileGrid, double width)`, `MaxOffset(FileGrid)`, `TopLeft(FileGrid)`;
  - `AssertRowAtTop(FileGrid, int index)`, `AssertAtEnd(FileGrid)`;
  - `DragWidths()`, `ShowScaled(int count, double scaling)`, `TopOf(FileGrid, Visual)`.

**Acceptance Criteria:**
- A width or tile-size change at the top leaves the view at the top. This includes a list that fits entirely and stops fitting after the change.
- With the last row fully visible (viewport bottom ≥ panel height − 1 px), a width change ends at the very end. This holds at every 10 px step of a 1270 → 400 → 1280 px drag, at 100%, 125% and 150% scaling.
- Otherwise, the first tile of the first row with at least half its height on screen has its row at the viewport top (±1 px) after the change. 49% scrolled past keeps that row; 51% takes the next. This holds at every step of the same drag, and back at 1280 px the original top row is at the top.
- Changing `ItemWidth`/`ItemHeight` keeps the top-left tile's row at the top.
- The existing pending-resize behaviour still holds: inserts and removals while pending, two resizes before layout, ScrollIntoView winning, a row aligned with the top.
- `dotnet build` shows 0 warnings, and `dotnet test --filter "Category!=Performance"` is green.

- [ ] **Step 1: Rewrite the resize tests for the new rules**

Replace the whole of `tests/TagSystem.App.Tests/VirtualizingUniformGridResizeTests.cs` with:

```csharp
using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;

namespace TagSystem.App.Tests;

/// <summary>
/// Resizing the window changes the grid's columns and (because tiles stretch to fill each
/// row) its row height, so the same pixel offset points at different items. The grid keeps
/// the user's place instead. At the top it stays at the top. With the last row fully visible
/// it stays at the very end. Otherwise the top-left tile, the first tile of the first row
/// with at least half its height on screen, has its row at the top of the viewport.
/// </summary>
public class VirtualizingUniformGridResizeTests
{
    private const int ItemCount = 10_000;

    [AvaloniaFact]
    public void Narrowing_the_window_keeps_the_top_left_tile_at_the_top()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo(MaxOffset(grid) - 2000);                      // near the end
        var tile = TopLeft(grid);

        Resize(grid, 400);

        Assert.Equal(2, grid.Panel.Columns);
        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Widening_the_window_keeps_the_top_left_tile_at_the_top()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray(), width: 400);
        grid.ScrollTo((grid.Scroll.Extent.Height / 2) + 77);
        var tile = TopLeft(grid);

        Resize(grid, 1280);

        Assert.Equal(7, grid.Panel.Columns);
        AssertRowAtTop(grid, tile);
    }

    [AvaloniaTheory]
    [InlineData(0.49, 0)]
    [InlineData(0.51, 1)]
    public void The_top_left_tile_is_in_the_first_row_at_least_half_on_screen(double scrolledPast, int rowsDown)
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        const int row = 500;
        grid.ScrollTo((row + scrolledPast) * grid.Panel.CellSize.Height);
        var tile = (row + rowsDown) * grid.Panel.Columns;
        Assert.Equal(tile, TopLeft(grid));

        Resize(grid, 400);

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Stretching_tiles_without_a_column_change_keeps_the_top_left_tile_at_the_top()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo((grid.Scroll.Extent.Height / 2) + 77);
        var tile = TopLeft(grid);
        var columns = grid.Panel.Columns;
        var cellHeight = grid.Panel.CellSize.Height;

        Resize(grid, 1240);                                         // still 7 columns, smaller tiles

        Assert.Equal(columns, grid.Panel.Columns);
        Assert.NotEqual(cellHeight, grid.Panel.CellSize.Height);
        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Changing_the_tile_size_keeps_the_top_left_tile_at_the_top()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo((grid.Scroll.Extent.Height / 2) + 77);
        var tile = TopLeft(grid);
        var columns = grid.Panel.Columns;

        grid.Panel.ItemWidth = 120;                                 // as a later Ctrl+wheel zoom would
        grid.Panel.ItemHeight = 120;
        Dispatcher.UIThread.RunJobs();

        Assert.NotEqual(columns, grid.Panel.Columns);
        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Resizing_at_the_top_stays_at_the_top()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());

        Resize(grid, 400);

        Assert.Equal(0, grid.Scroll.Offset.Y);
        AssertRowAtTop(grid, 0);
    }

    [AvaloniaFact]
    public void Narrowing_a_list_that_fits_stays_at_the_top()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, 20).ToArray());   // 3 rows of 7: at the top and at the end at once

        Resize(grid, 700);                                          // 5 rows of 4 no longer fit

        Assert.True(MaxOffset(grid) > 1, "the list should no longer fit");
        Assert.Equal(0, grid.Scroll.Offset.Y);
        AssertRowAtTop(grid, 0);
    }

    [AvaloniaFact]
    public void Narrowing_at_the_end_stays_at_the_end()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo(MaxOffset(grid));

        Resize(grid, 400);

        AssertAtEnd(grid);
    }

    [AvaloniaFact]
    public void Widening_at_the_end_stays_at_the_end()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray(), width: 400);
        grid.ScrollTo(MaxOffset(grid));

        Resize(grid, 1280);

        AssertAtEnd(grid);
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void Dragging_the_window_edge_keeps_the_top_left_tile_at_the_top(double scaling)
    {
        var grid = ShowScaled(ItemCount, scaling);
        grid.ScrollTo(MaxOffset(grid) - 2000);
        var tile = TopLeft(grid);

        foreach (var width in DragWidths())
        {
            Resize(grid, width);
            AssertRowAtTop(grid, tile);
        }

        Assert.Equal(tile, TopLeft(grid));                          // back at 1280 px: the original top row
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void Dragging_the_window_edge_at_the_end_stays_at_the_end(double scaling)
    {
        var grid = ShowScaled(ItemCount, scaling);
        grid.ScrollTo(MaxOffset(grid));

        foreach (var width in DragWidths())
        {
            Resize(grid, width);
            AssertAtEnd(grid);
        }
    }

    [AvaloniaFact]
    public void A_row_aligned_with_the_viewport_top_stays_the_top_row()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        var row = 1000;
        grid.ScrollTo(Math.Floor(row * grid.Panel.CellSize.Height));   // a sliver under a pixel of the row above shows
        var tile = TopLeft(grid);
        Assert.Equal(row * grid.Panel.Columns, tile);

        Resize(grid, 400);

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Two_resizes_before_the_first_is_laid_out_keep_the_top_left_tile_at_the_top()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo((grid.Scroll.Extent.Height / 2) + 77);
        var tile = TopLeft(grid);

        grid.ResizeLikeUser(900);
        grid.ResizeLikeUser(400);
        Dispatcher.UIThread.RunJobs();

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Inserting_items_while_a_resize_is_pending_keeps_the_same_tile_at_the_top()
    {
        var items = new ObservableCollection<int>(Enumerable.Range(0, ItemCount));
        var grid = FileGrid.Show(items);
        grid.ScrollTo(MaxOffset(grid) - 2000);
        var tile = TopLeft(grid);

        // Setting the size from code: the first layout pass measures at the new width but
        // still arranges at the old one, so the grid holds its place until the platform resize.
        grid.Window.Width = 400;
        grid.Window.UpdateLayout();
        items.Insert(0, -1);
        items.Insert(0, -2);
        items.Insert(0, -3);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(tile, grid.List.ContainerFromIndex(tile + 3)?.DataContext);
        AssertRowAtTop(grid, tile + 3);
    }

    [AvaloniaFact]
    public void Removing_the_top_left_tile_while_a_resize_is_pending_keeps_the_place()
    {
        var items = new ObservableCollection<int>(Enumerable.Range(0, ItemCount));
        var grid = FileGrid.Show(items);
        grid.ScrollTo(MaxOffset(grid) - 2000);
        var tile = TopLeft(grid);

        grid.Window.Width = 400;
        grid.Window.UpdateLayout();
        items.RemoveAt(tile);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(tile + 1, grid.List.ContainerFromIndex(tile)?.DataContext);
        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Scroll_into_view_during_a_pending_resize_wins_over_the_kept_place()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo(MaxOffset(grid) - 2000);

        grid.Window.Width = 400;                                    // from code: the place waits for the platform resize
        grid.Window.UpdateLayout();
        grid.List.ScrollIntoView(100);
        Dispatcher.UIThread.RunJobs();

        FileGrid.AssertOnScreen(grid.Scroll, grid.List.ContainerFromIndex(100)!);
    }

    private static void Resize(FileGrid grid, double width)
    {
        grid.ResizeLikeUser(width);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>A slow drag of the window edge, one layout pass per 10 px step: 1270 → 400 → 1280.</summary>
    private static IEnumerable<int> DragWidths()
    {
        for (var width = 1270; width >= 400; width -= 10)
        {
            yield return width;
        }

        for (var width = 410; width <= 1280; width += 10)
        {
            yield return width;
        }
    }

    private static FileGrid ShowScaled(int count, double scaling)
    {
        var grid = FileGrid.Show(Enumerable.Range(0, count).ToArray());
        grid.Window.SetRenderScaling(scaling);
        Dispatcher.UIThread.RunJobs();
        return grid;
    }

    private static double MaxOffset(FileGrid grid) => grid.Scroll.Extent.Height - grid.Scroll.Viewport.Height;

    /// <summary>
    /// The top-left tile as the user sees it: the first tile of the first row with at least
    /// half its height on screen, from the realized tiles' arranged positions.
    /// </summary>
    private static int TopLeft(FileGrid grid)
    {
        var index = grid.Panel.Children
            .Where(tile => tile.IsVisible && TopOf(grid, tile) + (tile.Bounds.Height / 2) >= 0)
            .Min(grid.List.IndexFromContainer);
        Assert.Equal(0, index % grid.Panel.Columns);
        return index;
    }

    /// <summary>Asserts that the row of the tile at <paramref name="index"/> sits at the top of the viewport.</summary>
    private static void AssertRowAtTop(FileGrid grid, int index)
    {
        var tile = grid.List.ContainerFromIndex(index);
        Assert.True(tile is { IsVisible: true }, $"tile {index} is not realized after the resize");
        Assert.Equal(0d, TopOf(grid, tile!), 1.0);
    }

    /// <summary>Asserts that the view is at the very end: the largest offset, with the last tile on screen.</summary>
    private static void AssertAtEnd(FileGrid grid)
    {
        Assert.Equal(MaxOffset(grid), grid.Scroll.Offset.Y, 0.5);
        FileGrid.AssertOnScreen(grid.Scroll, grid.List.ContainerFromIndex(grid.List.ItemCount - 1)!);
    }

    private static double TopOf(FileGrid grid, Visual tile) => tile.TranslatePoint(default, grid.Scroll)!.Value.Y;
}
```

Two old tests are deleted on purpose; Task 2 adds their replacements:
- `Narrowing_after_a_widening_that_reached_the_bottom_keeps_the_new_top_row_in_place`. Under this task's rules its view ends at the end. Replaced by `…reached_the_end_returns_to_the_top_left_tile`.
- `Narrowing_after_a_widening_that_reached_the_top_stays_at_the_top`. With this task's code it fails: its tile 6 is in row 0 at 7 columns, so the view does reach it, and the narrowing goes back to it. Replaced by `…reached_the_top_returns_to_the_top_left_tile`.

- [ ] **Step 2: Run the tests and check the expected failures**

Run: `dotnet test --filter "FullyQualifiedName~VirtualizingUniformGridResizeTests"`

Expected, against today's code, which keeps the fraction and reacts only to width:
- **Fail:** the tests asserting `AssertRowAtTop` after scrolling to a partial row: Narrowing, Widening, the half-visible theory, Stretching, Dragging (×3), Two_resizes, Inserting, Removing.
- **Fail:** `Changing_the_tile_size…`, because the tile size is not a trigger yet.
- **Fail:** `Narrowing_at_the_end_stays_at_the_end` and `Dragging_the_window_edge_at_the_end…` (×3), because today the top row is kept, not the end.
- **Pass:** `Resizing_at_the_top…`, `Narrowing_a_list_that_fits…`, `Widening_at_the_end…`, `A_row_aligned…`, `Scroll_into_view…`.

`A_row_aligned…` passes because its fraction is about 0. If a test outside these lists fails, stop and investigate before changing the panel.

- [ ] **Step 3: Implement the place decision in the panel**

In `src/TagSystem.App/Controls/VirtualizingUniformGrid.cs`:

(a) Replace the last two sentences of the class `<summary>` ("A width change re-flows the rows, … where it was instead.") with:

```csharp
/// A layout change (the width or the tile size) re-flows the rows, so the same scroll offset
/// would show other items. The panel keeps the user's place instead: at the top it stays at
/// the top, with the last row fully visible it stays at the very end, and otherwise the
/// top-left tile (the first tile of the first row at least half on screen) gets its row at
/// the top of the viewport.
```

(b) Replace the fields `_layoutWidth`, `_anchor` and `_settled` with:

```csharp
    private double _layoutWidth = double.NaN;
    private Size _layoutItemSize;
    private Place? _anchor;
    private (Place Place, double Top)? _settled;
```

(c) In `MeasureOverride`, replace the block from `if (width != _layoutWidth)` up to its closing brace with:

```csharp
        var itemSize = new Size(ItemWidth, ItemHeight);
        if (width != _layoutWidth || itemSize != _layoutItemSize)
        {
            if (!double.IsNaN(_layoutWidth))
            {
                KeepPlace(count);                                   // still the old layout here
            }

            _layoutWidth = width;
            _layoutItemSize = itemSize;
        }
```

(d) In `ScrollIntoView`, change the comment on `ClearAnchor();` to `// an explicit scroll wins over keeping the place`.

(e) In `OnItemsChanged`, replace everything from `_settled = null;` down to just before the final `InvalidateMeasure();` with:

```csharp
        _settled = null;                                            // the top row changed: decide afresh on the next change
        if (_anchor is { AtEnd: false } anchor)
        {
            var index = Math.Min(AnchorIndexAfter(e, anchor.Index), items.Count - 1);
            if (index < 0)
            {
                ClearAnchor();
            }
            else
            {
                _anchor = Place.Tile(index);
            }
        }
        else if (_anchor is not null && e.Action == NotifyCollectionChangedAction.Reset)
        {
            ClearAnchor();
        }
```

(f) Replace `AnchorTopRow`, `AnchorTop` and `ScrollToAnchor`, with their doc comments, by:

```csharp
    /// <summary>
    /// Called from measure when the layout is about to change (width or tile size), before
    /// the new layout is computed: decide where to keep the view, for <see cref="ApplyPlace"/>.
    /// At the top the view stays at the top on its own; that includes a list that fits
    /// entirely, so the top wins over the end. With the last row fully visible, it stays at
    /// the very end. Otherwise the top-left tile, the first tile of the first row with at
    /// least half its height on screen, gets its row at the top. While the view has not moved
    /// since the last correction, that correction's place is kept: deciding afresh at every
    /// step of a drag would drift by up to a row per column change.
    /// </summary>
    private void KeepPlace(int count)
    {
        if (_anchor is not null || count == 0 || _cellHeight <= 0 || _viewport.Height <= 0)
        {
            return;                                                 // already pending (repeated measure)
        }

        var rows = (count + _columns - 1) / _columns;
        if (_settled is { } settled && Math.Abs(_viewport.Top - settled.Top) <= 1)
        {
            _anchor = settled.Place.AtEnd ? Place.End : Place.Tile(Math.Min(settled.Place.Index, count - 1));
        }
        else if (_viewport.Top <= 1)
        {
            return;                                                 // at the top: stays at the top
        }
        else if (_viewport.Bottom >= (rows * _cellHeight) - 1)
        {
            _anchor = Place.End;
        }
        else
        {
            var row = Math.Min(Math.Ceiling((_viewport.Top / _cellHeight) - 0.5), rows - 1);
            _anchor = Place.Tile((int)row * _columns);
        }

        LayoutUpdated += OnLayoutUpdated;
    }

    /// <summary>Top of the row that holds the tile at <paramref name="index"/>, in the current layout.</summary>
    private double RowTop(int index) => (index / _columns) * _cellHeight;

    /// <summary>
    /// Scrolls to the pending place once a layout pass has arranged this panel at the width
    /// it was measured with (within a pixel, for layout rounding). Until then the
    /// ScrollViewer's extent, and so the largest offset it accepts, is the old one: the
    /// effective viewport changes mid-pass, and when the window size is set from code, arrange
    /// still uses the old size until the platform resize arrives. The offset moves relative to
    /// the current viewport, so an offset the ScrollViewer clamped meanwhile is accounted for.
    /// </summary>
    private void ApplyPlace()
    {
        if (_anchor is not { } place || Math.Abs(Bounds.Width - _layoutWidth) > 1)
        {
            return;
        }

        ClearAnchor();
        if (this.FindAncestorOfType<ScrollViewer>() is not { } scroll)
        {
            return;
        }

        // Clamp to the scrollable range here: the ScrollViewer coerces an offset beyond it but
        // keeps the requested value, and re-applies that when the extent grows later. Record
        // the top the scroll reached right away, so a change measured before the next arrange
        // decides from there.
        var before = scroll.Offset.Y;
        var max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        var target = place.AtEnd ? max : before + RowTop(place.Index) - _viewport.Top;
        var offset = Math.Clamp(target, 0, max);
        if (Math.Abs(offset - before) > 0.5)
        {
            scroll.SetCurrentValue(ScrollViewer.OffsetProperty, scroll.Offset.WithY(offset));
            _viewport = _viewport.WithY(_viewport.Top + scroll.Offset.Y - before);
            InvalidateMeasure();
        }

        // Keep the place for the next change only if the view really got there: when the
        // ScrollViewer clamped the scroll (the list now fits, or the tile's row cannot reach
        // the top near the end), the next change decides afresh.
        _settled = Math.Abs(scroll.Offset.Y - target) <= 1 ? (place, _viewport.Top) : null;
    }
```

(g) Change `OnLayoutUpdated` to `private void OnLayoutUpdated(object? sender, EventArgs e) => ApplyPlace();`.

(h) Update comments that name the old members: in `OnEffectiveViewportChanged`, the comment on `_settled = null;` becomes `// scrolled since: decide afresh on the next change`.

(i) Add the nested type at the end of the class, after `RecycleContainer`:

```csharp
    /// <summary>
    /// Where a layout change keeps the view: the row of the tile at <see cref="Index"/> at the
    /// top of the viewport, or (<see cref="AtEnd"/>) the very end of the list.
    /// </summary>
    private readonly record struct Place(bool AtEnd, int Index)
    {
        public static Place End => new(true, -1);

        public static Place Tile(int index) => new(false, index);
    }
```

- [ ] **Step 4: Run the resize tests**

Run: `dotnet test --filter "FullyQualifiedName~VirtualizingUniformGridResizeTests"`
Expected: all pass (21 test cases).

- [ ] **Step 5: Check that each rule is needed**

Make each change below, confirm that the named test fails, then revert it (`git diff` must show only Step 3's changes afterwards):
- Drop `|| itemSize != _layoutItemSize`: `Changing_the_tile_size…` fails.
- Move the `_viewport.Top <= 1` branch after the end branch: `Narrowing_a_list_that_fits…` fails.
- Delete the end branch: `Narrowing_at_the_end…` and `Dragging…at_the_end…` fail.
- Replace the row formula with `Math.Floor(_viewport.Top / _cellHeight)`: the half-visible theory's 0.51 case fails.
- Delete the `_settled` reuse branch: `Dragging_the_window_edge_keeps_the_top_left_tile…` fails, for at least one scaling.

- [ ] **Step 6: Run the full gate**

Run: `dotnet build` and expect 0 warnings and 0 errors. Then run `dotnet test --filter "Category!=Performance"`: all pass.

- [ ] **Step 7: Commit**

```bash
bash scripts/bd-save.sh && git add .beads/ src/TagSystem.App/Controls/VirtualizingUniformGrid.cs tests/TagSystem.App.Tests/VirtualizingUniformGridResizeTests.cs
git commit -m "Grid: on resize keep the top, the end or the top-left tile's row at the top (<task-1 bead id>)" -m "Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>
Claude-Session: (link removed)"
```

Do not push yet. Until Task 2 lands, the "pushed to an edge, then narrowed" case is untested and works only halfway. Push only after Task 3 (see "After all tasks").

---

### Task 2: Remember the place through forced edges and item changes after it

**Files:**
- Modify: `src/TagSystem.App/Controls/VirtualizingUniformGrid.cs` (`ApplyPlace`, `OnItemsChanged`)
- Test: `tests/TagSystem.App.Tests/VirtualizingUniformGridResizeTests.cs`

**Interfaces:**
- Consumes:
  - From Task 1: `Place`, `_anchor`, `_settled`, `ApplyPlace()`, `IndexAfter(NotifyCollectionChangedEventArgs, int)`, `AnchorIndexAfter(...)`.
  - Test helpers: `Resize`, `MaxOffset`, `TopLeft`, `AssertRowAtTop`, `AssertAtEnd`.
- Produces: `_settled` is always recorded after a place is applied, even when clamped. It survives item changes that leave the remembered tile's index unchanged.

**Acceptance Criteria:**
- Widen until the view must stop at the end (or until everything fits), then narrow without scrolling: the original top-left tile's row is at the top again.
- Scrolling after a resize makes the next resize choose a new top-left tile.
- Items appended after the remembered tile between drag steps keep that tile, with no drift. Back at the original width, the original top row is at the top.
- Items inserted before the remembered tile, or a Reset (new `ItemsSource`), make the next resize choose a new top-left tile.
- At the end, items appended between resizes: the next resize goes to the new end.
- `dotnet build` shows 0 warnings, and `dotnet test --filter "Category!=Performance"` is green.

- [ ] **Step 1: Write the failing tests**

In `VirtualizingUniformGridResizeTests`, add these tests before the `Resize` helper:

```csharp
    [AvaloniaFact]
    public void Narrowing_after_a_widening_that_reached_the_top_returns_to_the_top_left_tile()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, 20).ToArray(), width: 400);
        grid.ScrollTo(800);                                         // 2 columns: tile 8, which is in row 1 at 7 columns
        var tile = TopLeft(grid);
        Assert.Equal(8, tile);

        Resize(grid, 1280);                                         // all 20 items fit: the view must show the top
        Assert.Equal(0, grid.Scroll.Offset.Y);
        Resize(grid, 400);

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Narrowing_after_a_widening_that_reached_the_end_returns_to_the_top_left_tile()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray(), width: 400);
        grid.ScrollTo(MaxOffset(grid) - 500);
        var tile = TopLeft(grid);

        Resize(grid, 1280);                                         // the tile's row cannot reach the top: the view stops at the end
        AssertAtEnd(grid);
        Resize(grid, 400);

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Scrolling_after_a_resize_picks_a_new_top_left_tile()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo((grid.Scroll.Extent.Height / 2) + 77);
        Resize(grid, 900);
        grid.ScrollTo(grid.Scroll.Offset.Y + 3000);
        var tile = TopLeft(grid);

        Resize(grid, 400);

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Appending_items_between_resizes_keeps_the_top_left_tile()
    {
        var items = new ObservableCollection<int>(Enumerable.Range(0, ItemCount));
        var grid = FileGrid.Show(items);
        grid.ScrollTo(701.25 * grid.Panel.CellSize.Height);
        var tile = TopLeft(grid);
        Assert.Equal(4907, tile);

        Resize(grid, 900);                                          // 5 columns: tile 4907 shares a row with 4905
        items.Add(-1);                                              // e.g. a download arriving during the drag
        Dispatcher.UIThread.RunJobs();
        Resize(grid, 1280);

        AssertRowAtTop(grid, tile);
        Assert.Equal(tile, TopLeft(grid));
    }

    [AvaloniaFact]
    public void Inserting_items_before_the_top_left_tile_between_resizes_picks_a_new_one()
    {
        var items = new ObservableCollection<int>(Enumerable.Range(0, ItemCount));
        var grid = FileGrid.Show(items);
        grid.ScrollTo(701.25 * grid.Panel.CellSize.Height);         // tile 4907
        Resize(grid, 900);                                          // tile 4907 shares a row with 4905
        for (var i = 0; i < 10; i++)
        {
            items.Insert(0, -1 - i);                                // e.g. newest-first downloads: every tile moves along
        }

        Dispatcher.UIThread.RunJobs();
        var tile = TopLeft(grid);

        Resize(grid, 400);

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Replacing_the_items_between_resizes_picks_a_new_top_left_tile()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo(701.25 * grid.Panel.CellSize.Height);         // tile 4907
        Resize(grid, 900);                                          // tile 4907 shares a row with 4905
        var offset = grid.Scroll.Offset.Y;
        grid.List.ItemsSource = Enumerable.Range(0, ItemCount).Select(i => -i).ToArray();   // a new search: Reset
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(offset, grid.Scroll.Offset.Y, 1.0);
        var tile = TopLeft(grid);

        Resize(grid, 1280);

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaFact]
    public void Appending_items_at_the_end_between_resizes_goes_to_the_new_end()
    {
        var items = new ObservableCollection<int>(Enumerable.Range(0, ItemCount));
        var grid = FileGrid.Show(items);
        grid.ScrollTo(MaxOffset(grid));
        Resize(grid, 900);
        for (var i = 0; i < 20; i++)
        {
            items.Add(ItemCount + i);                               // below the view: the last row is no longer visible
        }

        Dispatcher.UIThread.RunJobs();
        Resize(grid, 400);

        AssertAtEnd(grid);
    }
```

- [ ] **Step 2: Run the tests and check the expected failures**

Run: `dotnet test --filter "FullyQualifiedName~VirtualizingUniformGridResizeTests"`

Expected:
- **Fail:** both `Narrowing_after_a_widening…returns_to_the_top_left_tile` tests, `Appending_items_between_resizes_keeps_the_top_left_tile` and `Appending_items_at_the_end_between_resizes_goes_to_the_new_end`.
- **Pass:** `Scrolling_after_a_resize…`, `Inserting_items_before…` and `Replacing_the_items…`. They guard the forget rules, which Task 1 already enforces by forgetting on any change.
- If the `Assert.Equal(offset, …)` line in `Replacing_the_items…` fails, Avalonia resets the scroll offset on an `ItemsSource` change. The forget-on-scroll rule then already covers Reset. Change that line to `Assert.Equal(0, grid.Scroll.Offset.Y);` and say so in the commit message.

- [ ] **Step 3: Implement**

(a) In `ApplyPlace`, replace the last statement and its comment with:

```csharp
        // Remember the place with the top the view actually reached, even when the ScrollViewer
        // clamped it (the list now fits, or the tile's row cannot reach the top near the end):
        // the next change, if the user has not scrolled meanwhile, goes back to the same place.
        _settled = (place, _viewport.Top);
```

`target` is still used to compute `offset`, so no variable becomes unused.

(b) In `OnItemsChanged`, replace the block written in Task 1 (from `_settled = null;` down to just before the final `InvalidateMeasure();`) with:

```csharp
        // The remembered place outlives a change after its tile (downloads appended during a
        // drag) but not one that moves, removes or replaces the tile: what is on screen moved,
        // so the next change decides afresh. "End" outlives everything but a Reset.
        var reset = e.Action == NotifyCollectionChangedAction.Reset;
        if (_settled is { } settled && (reset || (!settled.Place.AtEnd && IndexAfter(e, settled.Place.Index) != settled.Place.Index)))
        {
            _settled = null;
        }

        if (_anchor is { } anchor && (reset || !anchor.AtEnd))
        {
            var index = reset ? -1 : Math.Min(AnchorIndexAfter(e, anchor.Index), items.Count - 1);
            if (index < 0)
            {
                ClearAnchor();
            }
            else
            {
                _anchor = Place.Tile(index);
            }
        }
```

- [ ] **Step 4: Run the resize tests**

Run: `dotnet test --filter "FullyQualifiedName~VirtualizingUniformGridResizeTests"`
Expected: all pass (28 test cases).

- [ ] **Step 5: Check that each rule is needed**

Make each change below, confirm that the named tests fail, then revert it:
- Restore Task 1's `_settled = Math.Abs(scroll.Offset.Y - target) <= 1 ? (place, _viewport.Top) : null;`: both "returns to the top-left tile" tests fail.
- Replace the `_settled` condition with `true`, which forgets on every change: both `Appending…` tests fail.
- Replace the `_settled` condition with `reset`, which never forgets a moved tile: `Inserting_items_before…` fails.
- Replace the `_settled` condition with `!settled.Place.AtEnd && IndexAfter(...) != settled.Place.Index`, which forgets nothing on a Reset: `Replacing_the_items…` fails.

  If `Replacing_the_items…` uses the offset-reset fallback from Step 2, this check cannot fail. Note that in the commit message.

- [ ] **Step 6: Run the full gate**

Run: `dotnet build` and expect 0 warnings. Then run `dotnet test --filter "Category!=Performance"`: all pass.

- [ ] **Step 7: Commit**

```bash
bash scripts/bd-save.sh && git add .beads/ src/TagSystem.App/Controls/VirtualizingUniformGrid.cs tests/TagSystem.App.Tests/VirtualizingUniformGridResizeTests.cs
git commit -m "Grid: remember the resize place through forced edges and appends (<task-2 bead id>)" -m "Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>
Claude-Session: (link removed)"
```

---

### Task 3: Keep the end (or the remembered place) on a height-only resize

**Files:**
- Modify: `src/TagSystem.App/Controls/VirtualizingUniformGrid.cs` (`KeepPlace`, `MeasureOverride`, `OnEffectiveViewportChanged`, class summary)
- Modify: `tests/TagSystem.App.Tests/FileGrid.cs` (`ResizeLikeUser`)
- Modify: `docs/windows-smoke/M0.md` (step 7)
- Test: `tests/TagSystem.App.Tests/VirtualizingUniformGridResizeTests.cs`

**Interfaces:**
- Consumes:
  - From Tasks 1–2: `KeepPlace(int count)`, `_settled`, `ApplyPlace()`.
  - Test helpers: `TopLeft`, `AssertRowAtTop`, `AssertAtEnd`, `MaxOffset`, `DragWidths`.
- Produces:
  - `KeepPlace(int count, bool reflow)`;
  - `FileGrid.ResizeLikeUser(double width, double? height = null)`;
  - the test helper `Resize(FileGrid grid, double width, double? height = null)`.

**Acceptance Criteria:**
- At the end, shrinking or growing the window's height keeps the view at the very end.
- Mid-list with no remembered place, a height change leaves the offset unchanged. A half-visible row is not snapped.
- After a resize that stopped at the end, with the top-left tile remembered, a shorter window brings that tile's row to the top.
- A corner drag (width and height at each step) keeps the end at every step when started at the end, and the top-left tile's row at the top when started mid-list.
- A height change to or from 0 (first layout, minimize) does not scroll. The offset is unchanged while minimized and after restore.
- Windows checklist step 7 includes the end case.
- `dotnet build` shows 0 warnings, and `dotnet test --filter "Category!=Performance"` is green.

- [ ] **Step 1: Let tests resize the height**

In `tests/TagSystem.App.Tests/FileGrid.cs`, replace `ResizeLikeUser` with the version below, keeping its doc comment and adding the `<param>`:

```csharp
    /// <param name="height">The new client height; the current one when null.</param>
    public void ResizeLikeUser(double width, double? height = null)
    {
        var impl = Window.PlatformImpl!;
        var resize = impl.GetType().GetMethods().Single(method => method.Name == "Resize" && method.GetParameters().Length == 2);
        resize.Invoke(impl, [new Size(width, height ?? Window.ClientSize.Height), WindowResizeReason.User]);
    }
```

In `VirtualizingUniformGridResizeTests`, replace the `Resize` helper with:

```csharp
    private static void Resize(FileGrid grid, double width, double? height = null)
    {
        grid.ResizeLikeUser(width, height);
        Dispatcher.UIThread.RunJobs();
    }
```

- [ ] **Step 2: Write the failing tests**

Add these tests before the `Resize` helper:

```csharp
    [AvaloniaTheory]
    [InlineData(500)]
    [InlineData(1000)]
    public void Changing_the_height_at_the_end_stays_at_the_end(double height)
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo(MaxOffset(grid));

        Resize(grid, 1280, height);

        AssertAtEnd(grid);
    }

    [AvaloniaTheory]
    [InlineData(500)]
    [InlineData(1000)]
    public void Changing_the_height_mid_list_moves_nothing(double height)
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo(500.3 * grid.Panel.CellSize.Height);          // the top row partly scrolled past: no snap
        var offset = grid.Scroll.Offset.Y;

        Resize(grid, 1280, height);

        Assert.Equal(offset, grid.Scroll.Offset.Y, 0.5);
    }

    [AvaloniaFact]
    public void Shrinking_the_height_after_a_resize_that_stopped_at_the_end_brings_back_the_top_left_tile()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray(), width: 400);
        grid.ScrollTo(MaxOffset(grid) - 500);
        var tile = TopLeft(grid);
        Resize(grid, 1280);                                         // the tile's row cannot reach the top: stops at the end
        AssertAtEnd(grid);

        Resize(grid, 1280, 400);                                    // a shorter window: now it can

        AssertRowAtTop(grid, tile);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Dragging_the_window_corner_keeps_the_place(bool atEnd)
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        grid.ScrollTo(atEnd ? MaxOffset(grid) : MaxOffset(grid) - 2000);
        var tile = TopLeft(grid);

        foreach (var width in DragWidths())
        {
            Resize(grid, width, 800 - ((1280 - width) / 3.0));       // the corner: 800 → about 507 px tall, and back
            if (atEnd)
            {
                AssertAtEnd(grid);
            }
            else
            {
                AssertRowAtTop(grid, tile);
            }
        }
    }

    [AvaloniaFact]
    public void Minimizing_to_a_height_of_zero_and_restoring_keeps_the_offset()
    {
        var grid = FileGrid.Show(Enumerable.Range(0, ItemCount).ToArray());
        Assert.Equal(0, grid.Scroll.Offset.Y);                      // the first layout (height 0 → 800) did not scroll
        grid.ScrollTo(MaxOffset(grid));                             // at the end, where a height change scrolls
        var offset = grid.Scroll.Offset.Y;

        Resize(grid, 1280, 0);
        Assert.Equal(offset, grid.Scroll.Offset.Y, 0.5);
        Resize(grid, 1280, 800);

        Assert.Equal(offset, grid.Scroll.Offset.Y, 0.5);
        AssertAtEnd(grid);
    }
```

- [ ] **Step 3: Run the tests and check the expected failures**

Run: `dotnet test --filter "FullyQualifiedName~VirtualizingUniformGridResizeTests"`

Expected:
- **Fail:** `Changing_the_height_at_the_end_stays_at_the_end(500)` and `Shrinking_the_height_after_a_resize_that_stopped_at_the_end…`. The height is not a trigger yet.
- **Pass:** `Changing_the_height_at_the_end…(1000)`, because the ScrollViewer clamps a taller window to the end itself.
- **Pass:** `Changing_the_height_mid_list…`, `Dragging_the_window_corner…` and `Minimizing…`. Every corner step also changes the width, which already triggers. These are guards for Step 4.

- [ ] **Step 4: Implement**

(a) Replace `KeepPlace` (Task 1 version) with:

```csharp
    /// <summary>
    /// Called when the layout is about to change (from measure, <paramref name="reflow"/> true:
    /// width or tile size) or the viewport height is about to change (from the effective
    /// viewport change, <paramref name="reflow"/> false), before either takes effect: decide
    /// where to keep the view, for <see cref="ApplyPlace"/>. At the top the view stays at the
    /// top on its own; that includes a list that fits entirely, so the top wins over the end.
    /// With the last row fully visible, it stays at the very end. Otherwise, on a re-flow, the
    /// top-left tile, the first tile of the first row with at least half its height on
    /// screen, gets its row at the top; a height change moves no row, so it keeps the offset.
    /// While the view has not moved since the last correction, that correction's place is
    /// kept: deciding afresh at every step of a drag would drift by up to a row per column change.
    /// </summary>
    private void KeepPlace(int count, bool reflow)
    {
        if (_anchor is not null || count == 0 || _cellHeight <= 0 || _viewport.Height <= 0)
        {
            return;                                                 // already pending (repeated measure)
        }

        var rows = (count + _columns - 1) / _columns;
        if (_settled is { } settled && Math.Abs(_viewport.Top - settled.Top) <= 1)
        {
            _anchor = settled.Place.AtEnd ? Place.End : Place.Tile(Math.Min(settled.Place.Index, count - 1));
        }
        else if (_viewport.Top <= 1)
        {
            return;                                                 // at the top: stays at the top
        }
        else if (_viewport.Bottom >= (rows * _cellHeight) - 1)
        {
            _anchor = Place.End;
        }
        else if (!reflow)
        {
            return;                                                 // a height change moves no row: nothing to correct
        }
        else
        {
            var row = Math.Min(Math.Ceiling((_viewport.Top / _cellHeight) - 0.5), rows - 1);
            _anchor = Place.Tile((int)row * _columns);
        }

        LayoutUpdated += OnLayoutUpdated;
    }
```

(b) In `MeasureOverride`, change `KeepPlace(count);` to `KeepPlace(count, reflow: true);`.

(c) Replace `OnEffectiveViewportChanged` with:

```csharp
    private void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        var viewport = e.EffectiveViewport;
        if (viewport != _viewport)
        {
            // A height change re-flows nothing, but at the end (or with a place remembered) the
            // view should stay there: decide from the old viewport now, before the offset the
            // ScrollViewer lowers for a taller window shows up as a scroll below. A height of 0
            // (the first layout, a minimized window) is ignored.
            if (viewport.Height != _viewport.Height && viewport.Height > 0 && _viewport.Height > 0)
            {
                KeepPlace(Items.Count, reflow: false);
            }

            _viewport = viewport;
            _scrollToIndex = -1;
            InvalidateMeasure();
        }

        if (_settled is { } settled && Math.Abs(_viewport.Top - settled.Top) > 1)
        {
            _settled = null;                                        // scrolled since: decide afresh on the next change
        }
    }
```

(d) Append to the class `<summary>`, after the sentence added in Task 1:

```csharp
/// A height change re-flows nothing; at the very end (or with a place remembered from a
/// resize the user has not scrolled away from) the panel keeps that place too.
```

- [ ] **Step 5: Run the resize tests**

Run: `dotnet test --filter "FullyQualifiedName~VirtualizingUniformGridResizeTests"`
Expected: all pass (36 test cases).

- [ ] **Step 6: Check that each rule is needed**

Make each change below, confirm that the named tests fail, then revert it:
- Delete the `KeepPlace(Items.Count, reflow: false);` call: `Changing_the_height_at_the_end…(500)` and `Shrinking_the_height_after…` fail.
- Delete the `else if (!reflow)` branch: `Changing_the_height_mid_list_moves_nothing` fails.
- Drop `&& viewport.Height > 0 && _viewport.Height > 0`: `Minimizing…` fails on its first offset assertion.

  If headless raises no effective-viewport change at height 0, this check cannot fail. Say so in the commit message.

- [ ] **Step 7: Update the Windows checklist**

In `docs/windows-smoke/M0.md`, replace step 7 with:

```markdown
7. Resize the window narrower and wider. Columns reflow; tiles stay square and fill each row. Then scroll near the end and drag the window edge slowly to its narrowest and back: the row of the top-left tile moves to the top and stays there the whole time (no jump, no flash of other rows), and back at the original width the original top row is at the top. Then scroll to the very end and drag the side edge, then the bottom edge: the last row stays at the bottom of the window.
```

- [ ] **Step 8: Run the full gate**

Run: `dotnet build` and expect 0 warnings. Then run `dotnet test --filter "Category!=Performance"`: all pass. Then run `dotnet test --filter "Category=Performance" --logger "console;verbosity=detailed"`: the grid budgets still pass (wheel step < 8 ms, page step < 16 ms).

- [ ] **Step 9: Commit**

```bash
bash scripts/bd-save.sh && git add .beads/ src/TagSystem.App/Controls/VirtualizingUniformGrid.cs tests/TagSystem.App.Tests/FileGrid.cs tests/TagSystem.App.Tests/VirtualizingUniformGridResizeTests.cs docs/windows-smoke/M0.md
git commit -m "Grid: keep the end on a height-only resize; checklist step 7 (<task-3 bead id>)" -m "Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>
Claude-Session: (link removed)"
```

---

## After all tasks

1. Have a reviewer check all three commits against the spec.
2. Push to `claude/exciting-ritchie-va7irq` and wait for CI to pass on Linux and Windows.
3. Update the PR [RAZUMNO/Tag-System#1](https://github.com/RAZUMNO/Tag-System/pull/1) description (`gh api -X PATCH repos/RAZUMNO/Tag-System/pulls/1 -F body=@<file>`). Describe the new rules, the test count and the updated step 7. Keep the attribution footer.
4. Ask the user to re-run step 7 on the new `TagSystem-win-x64` artifact. The M0 epic `ts-i9e` closes after they confirm.

## Stress Test Results: grid resize place plan (`ts-brd`)

### Resolved decisions
- **Three tasks, with a temporary gap:** Task 1 deletes two "pushed to an edge" tests, and Task 2 adds their replacements. The tasks stay separate so each can be reviewed and pinned to one rule. Push only after Task 3, so the in-between state never reaches the PR or a Windows build. Agreed with the user.
- **Test runtime:** today's resize tests take about 7 s; each drag run takes 0.7–2 s (measured). Eight drag runs add about 10 s. Acceptable.
- **Hard-coded geometry:** the existing tests already assert 7 columns at 1280 px and 2 at 400 px. That puts 900 px at 5 columns, tile 4907 at the start of row 701, and 20 items within one viewport at 1280 px. Sanity asserts (`Assert.Equal(4907, tile)`, `Assert.Equal(8, tile)`, `MaxOffset > 1`) flag any theme change that shifts these.
- **Headless assumptions in Task 3:** the height resize goes through the same platform `Resize` as the width. Steps 2 and 6 have fallbacks for an `ItemsSource` change that resets the offset, and for height 0 raising no viewport change.
- **`LayoutUpdated` subscribed from `EffectiveViewportChanged`:** if it does not fire in the same pass, the `InvalidateMeasure` in the handler causes another pass, and it fires there.
- **Security & risk:** no security surface (layout only). N/A.

### Changes made
- Task 1, Step 7: do not push until Task 3 is done.

### Deferred
- None.

### Confidence
- Overall: High.
- Area of concern: headless resizes stand in for a real Windows drag. The user re-runs checklist step 7 on the CI build before the M0 epic closes.
