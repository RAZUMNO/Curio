# M0 grid benchmark

Headless Avalonia 12.2.1, Skia, 500,000 items, 1280×800 window, 160 px cells,
average of 100 scroll steps after 30 warm-up steps.

| Layout | 120 px wheel step | 800 px page step | Spike (2026-12-09, 4-core cloud VM) |
|---|---|---|---|
| `VirtualizingUniformGrid` (ItemsControl containers) | 1.4–2.3 ms | 8.5–13.6 ms | 2.4–3.1 ms / 6.1–9.0 ms |
| `ItemsRepeater` + `UniformGridLayout` (no containers) | 2.6–5.3 ms | n/a | 0.9–1.6 ms |
| **Budget** | **< 8 ms** | **< 16 ms** | |

ItemsRepeater is faster in raw layout because it creates no item containers. That is
also why it lacks ListBox selection, keyboard navigation and accessibility, which
`VirtualizingUniformGrid` gets from `ItemsControl`. Both are far inside the frame
budget, so the ST-10 decision stands. Real 60 fps scrolling is confirmed on Windows by
`docs/windows-smoke/M0.md`, step 6.
