# MU: installer and updates, measurements

## Velopack in the app (MU plan, Task 4)

The published Linux app (`dotnet publish src/Curio.App -c Release -r linux-x64`), before (the commit ahead of Task 4) and
after, Linux cloud container, 4 cores. Start: the whole run of `Curio --self-test-tag-search`, in turns, median of 20 after
a warm-up; it includes what `Main` gained.

| | Before | After | Difference | Limit |
|---|---|---|---|---|
| Publish folder, without `.dbg` and `.pdb` | 68.32 MB | 69.19 MB | +0.87 MB | +3 MB |
| Start, median | 22.0 ms | 21.6 ms | none that can be told apart | +20 ms |

Windows is not measured: there Velopack also opens its log file in another folder.
