# Grid keeps your place on resize: top-left tile, end, top (design spec)

- **Date:** 2026-12-10 · **Status:** approved in brainstorm `ts-ioj`
- **Scope:** `VirtualizingUniformGrid` (M0 epic `ts-i9e`). Refines the resize fix `ts-i9e.17`.
  Focus-aware anchoring stays a separate follow-up (`ts-i9e.18`).

## 1. Problem

The `ts-i9e.17` fix keeps the first tile of the top visible row where it was during a
resize, including the fraction of that row scrolled past. The user's Windows check
confirmed that works, and asked for clearer rules:

- When not at the end, remember the top-left tile and show the rows starting from it.
- When at the end, stay at the very end.
- When both apply (a large window with few items), show the top rows.

## 2. Behaviour

### 2.1 Where you are

When the tile layout changes, the grid decides where you are. The layout changes when the
grid's width changes (window, side panes) or the tile size changes (`ItemWidth`,
`ItemHeight`, e.g. a later Ctrl+wheel zoom; that milestone may anchor on another tile,
such as the one under the pointer). The grid checks these in order, using the layout from
before the change:

1. **At the top:** the viewport top is within 1 px of 0. Nothing moves; the view stays at
   the top. This includes a list that fits entirely, which is both at the top and at the
   end. Top wins.
2. **At the end:** the last row is fully visible, i.e. the viewport bottom is at least the
   panel height minus 1 px. After the change, the view scrolls to the very end (the
   largest offset the ScrollViewer allows).
3. **Anywhere else: the top-left tile.** That is the first tile of the first row with at
   least half its height on screen: row `ceil(top / cellHeight - 0.5)`, capped at the last
   row. At exactly half hidden, the row counts. After the change, that tile's row sits
   exactly at the top of the viewport. If the remaining rows cannot fill the viewport, the
   ScrollViewer limits the offset and the view stops at the end.

Tiles keep their order, so after a re-flow the remembered tile can sit partway along its row
(at 2 columns, tile 9891 shares a row with 9890). Returning to the original width puts
the original top row back exactly.

### 2.2 Height changes

A height-only resize does not re-flow tiles.

- If the grid remembers a place (2.3), or you are at the end and not at the top (2.1), the
  grid applies that place after the change. Shrinking the window at the end keeps the
  last row at the bottom.
- Otherwise, nothing moves. The top row is already in place, and a half-visible row is not
  snapped.
- A change to or from a height of 0 is ignored: before the first layout, or a host that
  collapses the grid to nothing (minimizing does not report one, because Avalonia 12.2.1's
  Win32 backend raises no resize on minimize). When the height comes back, the scroll offset
  is what it was, so the place is kept.

### 2.3 How long the place is remembered

After applying a place, the grid remembers it, the tile or "end", together with the
viewport top it left the view at. At the next layout or height change, if the viewport top
is still within 1 px of that value, the grid reuses the remembered place instead of
deciding afresh. So:

- A drag keeps the same tile the whole way. Re-deciding at each step would drift by up to
  a row per column change.
- The place survives being pushed to an edge. Example: widening until the view must stop
  at the end, or until everything fits, then narrowing again returns to the original tile.

The grid forgets the remembered place when:

- **You scroll.** The grid sees the viewport top move more than 1 px away from the value
  it recorded, while no change is pending.
- **ScrollIntoView** runs, e.g. arrow keys move focus to a tile off screen. This also
  cancels a pending change.
- **The items change at or before the remembered tile** while no change is pending: an
  insert, removal, replacement or move that changes the tile's index, or replaces or
  removes its item. What's on screen moved, so the next change decides afresh. A change
  after the tile (e.g. downloads appended at the end during a drag) keeps the place.
  Otherwise each drag step would re-pick the first tile of the top row and drift.
- **A Reset** (e.g. a new search) always forgets. Otherwise, a remembered "end" is kept
  through item changes, so the next change goes to the very end, including any new items.

While a change is pending, a tile place follows its item through inserts and removals. If
its item is removed, the tile that takes its place is used. A Reset cancels the pending
change. An "end" place stays "end".

## 3. Design

All of it lives in `VirtualizingUniformGrid` (rejected: Avalonia's built-in scroll
anchoring, which reports stale bounds for containers reused mid-resize, shifts the view
sideways and has no "end" mode; and handling it in `MainWindow`, which splits the logic
and misses width changes that do not come from the window).

- **Place:** a private value, either `Tile(index)` or `End`. It replaces today's
  `(Index, Fraction)` anchor. A pending place (`_anchor`) and a remembered place with its
  viewport top (`_settled`) keep the roles they have today.
- **Layout trigger:** in `MeasureOverride`, compare `(width, ItemWidth, ItemHeight)` with
  the previous measure. On a change, decide the place from the old `_columns`,
  `_cellHeight`, item count and `_viewport` (2.1, 2.3) before recomputing the layout.
- **Height trigger:** in `OnEffectiveViewportChanged`, when the viewport height changes,
  both the old and new heights are above 0, and no place is pending, decide from the
  previous `_viewport`, which is still in the current layout (2.2). Decide before the
  "you scrolled" check below: a taller window at the end makes the ScrollViewer lower the
  offset in the same pass.
- **Apply:** unchanged timing. On `LayoutUpdated`, once the panel is arranged at the width
  it was measured with, set the ScrollViewer offset:
  - Tile: the target is the tile's row top in the new layout.
  - End: the target is the largest allowed offset.

  Clamp the target to `[0, Extent − Viewport]`. Then record the place with the viewport
  top actually reached, even if clamped (2.3).
- **Current extent (added in Task 1, root cause found at 125%/175%):** Avalonia 12.2.1
  does not invalidate a control's arrange when a measure from above gives it a new size.
  Layout rounding can give two available widths the same arranged size, and then the
  ScrollContentPresenter is never re-arranged with the panel's new height, so the extent
  stays stale. In the real `MainWindow` at 175%, with whole-pixel window sizes, this hit 157
  of 966 drag steps. So `MeasureOverride` calls `InvalidateArrange()` on the ancestor
  `ScrollContentPresenter` whenever its desired size changes. `ApplyPlace` relies on that
  to see the current extent; do not remove it.
- **Same-frame offset (added for ts-i9e.19.2, found in the Windows smoke re-check):**
  on Win32 a resize lays the window out synchronously inside WM_SIZE
  (`TopLevel.HandleResized` → `ExecuteLayoutPass`), and the WM_PAINT that follows renders
  with `flushRenderPass: false`, without running layout queued since. Setting the offset
  in `LayoutUpdated` only queues the pass that moves the rows, so every drag step away
  from the top showed one frame of the old offset in the new layout: visible flicker,
  even when tiles only stretched, with no column change. So `ApplyPlace` calls
  `UpdateLayout()` right after it changes the offset, which runs that pass before the
  resize returns. The nested pass raises `LayoutUpdated` again; `ApplyPlace` has already
  unsubscribed (`ClearAnchor`) by then, which keeps it from recursing. The drag, corner,
  height and 175% tests check every painted step through `FileGrid.CheckEachPaintedResize`,
  which runs right after the resize is handled.
- **Forget:** `ScrollIntoView` clears the remembered place. `OnItemsChanged`, when nothing
  is pending, clears it on a Reset, or when the change moves, removes or replaces the
  remembered tile; "end" survives other changes. `OnEffectiveViewportChanged` clears it
  when the top moved more than 1 px and nothing is pending.

Known behaviours carried over from `ts-i9e.17` (memory `avalonia12-gotchas`):
- `EffectiveViewportChanged` fires mid-pass with the old extent. `LayoutUpdated` is the
  safe point to scroll.
- The ScrollViewer re-applies an out-of-range requested offset when the extent grows, so
  clamp the request yourself.

## 4. Testing

`tests/TagSystem.App.Tests/VirtualizingUniformGridResizeTests.cs` resizes through the
platform resize path (`FileGrid.ResizeLikeUser`). Tests to rewrite or add:

- Existing tests rewritten to the new rule: the remembered tile's row is at the top
  (within 1 px), not offset by the old fraction. This covers narrowing, widening,
  stretching without a column change, the top case, widening at the end, inserting and
  removing while pending, a row already aligned with the top, two resizes before layout,
  and ScrollIntoView while pending.
- Half-visible choice: 49% of a row scrolled past keeps that row; 51% takes the next one.
- At the end: narrowing stays at the end; a full drag (1270 → 400 → 1270 px, 10 px steps)
  stays at the end at every step, at 100%, 125% and 150% scaling.
- Mid-list drag at 100%, 125% and 150%: the same tile's row is at the top at every step,
  and back at 1270 px the original top row is at the top.
- Everything fits (20 items, wide window): narrowing stays at the top.
- Returning after being pushed:
  - Widen until the view stops at the end, then narrow: the original tile is back at the
    top.
  - Widen until everything fits, then narrow: likewise. This replaces today's
    "stays at the top" expectation.
- Tile-size change (`ItemWidth`): the tile's row stays at the top.
- Height-only resize:
  - At the end, shrinking or growing the window keeps the last row at the bottom.
  - Mid-list, nothing moves (offset unchanged, no snap).
  - Corner drag (width and height in one step), at the end and mid-list: the same rules
    hold.
- Scroll after a resize, then resize again: a new top-left tile is chosen.
- Items changed between resizes:
  - Inserted before the remembered tile: the next resize chooses a new top-left tile.
  - Appended after it: the next resize keeps the same tile, so a drag does not drift.
  - At the end with items appended: the next resize goes to the new end.
  - Reset: a new top-left tile is chosen.
- Height to 0 and back (a host collapsed to nothing, then restored): the offset is unchanged.
  The first layout of a new window does not scroll.
- Width to 0 and back (the splitters squeeze the grid to nothing): the top-left tile's row
  is at the top again in the restored layout.

Remove each rule in turn and confirm a test fails. A reviewer subagent checks the change.
CI must be green on Linux and Windows.

**Windows checklist** (`docs/windows-smoke/M0.md` step 7): add "scroll to the very end and
drag the window's side and bottom edges: the last row stays at the bottom."

## Stress Test Results: grid resize place (`ts-o48`)

### Resolved decisions
- **Item changes between resizes:** keep the remembered tile when the change lands after it;
  forget it when the change moves, removes or replaces it. Keep "end" through changes.
  Always forget on Reset. This avoids drift when downloads append during a drag, and avoids
  a jump to a moved tile after inserts above the view (an Inbox sorted newest first).
- **Zero-height viewport:** ignore height changes to or from 0 (first layout, a collapsed host; minimizing on Win32 reports no 0 height, see §2.2).
- **Tile-size trigger:** keep `ItemWidth`/`ItemHeight` changes as a trigger now. The zoom
  milestone may anchor on another tile.
- **Scale:** deciding is O(1). At 1M items, offsets of about 24M px are exact in `double`.
- **Security & risk:** no security surface (layout only, no input, files or storage). N/A.
- **Pending place never applied:** it applies once the panel is arranged at the width it
  was measured with. A real platform resize always arranges at that width (headless tests
  use the platform resize path). This is unchanged from `ts-i9e.17`, which two reviews
  checked.
- **Focus:** keeping the focused tile in view stays `ts-i9e.18`.

### Changes made
- 2.1: note that the zoom milestone may anchor on another tile.
- 2.2: ignore height changes to or from 0.
- 2.3: the item-change rule above replaces "any item change forgets".
- 3: the height-trigger guard and its order; the forget rules.
- 4: tests for the item-change cases and for a height of 0.

### Deferred
- Keeping the place when items are inserted above the view without a resize. That is a
  separate behaviour, for when downloads arrive (later milestone).
- Focus-aware anchoring (`ts-i9e.18`).

### Confidence
- Overall: High.
- Area of concern: the height trigger is new. Its tests must cover a corner drag (width and
  height in one step) and a taller window at the end, where the ScrollViewer moves the
  offset itself.
