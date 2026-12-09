# M0 grid benchmark

Headless Avalonia 12.2.1, Skia, 500,000 items, 1280×800 window, 160 px cells (8 columns),
average of 100 scroll steps after 30 warm-up steps. Only layout is timed (measure, arrange
and container preparation); nothing is rendered. Source:
`tests/TagSystem.App.Tests/GridPerformanceTests.cs` (trait `Category=Performance`).

## Results

Measured on 2026-12-09 after Task 7 fix round 1 (focused tile kept realized):
**Debug build** (the `dotnet test` default), .NET SDK 10.0.405, **4-core cloud VM** (Linux
container), 3 runs. Each run started with a 1-minute load average of 0.46–0.47, with no
other build or test running.

| Layout | 120 px wheel step | 800 px page step |
|---|---|---|
| `VirtualizingUniformGrid` (ItemsControl containers) | 0.85–1.18 ms | 7.0–11.1 ms |
| `ItemsRepeater` + `UniformGridLayout` (no containers) | 1.4–2.4 ms | not measured |
| **Budget** | **< 8 ms** | **< 16 ms** |

Run-to-run spread on this VM is large. Six more runs of the same build that day, started
at a 1-minute load average of 1.6–2.8 (left over from the preceding test runs), stayed
within 0.66–1.78 ms per wheel step and 6.5–10.9 ms per page step.

For reference, the plan's spike measured 2.4–3.1 ms / 6.1–9.0 ms for the grid and
0.9–1.6 ms for ItemsRepeater on a similar VM. Its build configuration and load were not
recorded.

## What the numbers show

- **Wheel step:** wide headroom. The slowest run used 1.18 ms of the 8 ms budget (about 7×).
- **Page step:** thin headroom. The slowest run used 11.1 ms of the 16 ms budget (about
  1.4×). A page step costs about 8–9× a wheel step in these runs: scrolling 800 px moves
  5 rows out of the realized range, so about 40 containers are cleared and re-prepared,
  against about 6 per 120 px step. The benchmark tile is a single `Border`; real tiles
  (thumbnail, badges) cost more per container, so re-measure the page step whenever the
  tile template grows.
- **ItemsRepeater** was slower than the grid's wheel step in all three runs above (and in
  five of the six extra runs), even though it creates no item containers. We did not
  profile why.

ST-10 chose `VirtualizingUniformGrid` for its features, not its speed: ItemsRepeater has no
ListBox selection, keyboard navigation or accessibility, which `VirtualizingUniformGrid`
gets from `ItemsControl`. The data supports that choice for the wheel step. The page step
is within budget, but with little margin. Headless timings are a proxy: real 60 fps
scrolling is checked on Windows by `docs/windows-smoke/M0.md`, step 6 (written in Task 9).
