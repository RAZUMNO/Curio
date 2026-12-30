# Lessons

Traps that cost time once. Read the part that matches your work. Add a lesson when the code can't tell the next
person, and say how it was found.

## Avalonia 12.2.1: controls and tests

- `Avalonia.Headless.XUnit` 12.2.2 needs xunit.v3 3.2.x, not 4.x. Use `[assembly: AvaloniaTestApplication]`
  (namespace `Avalonia.Headless`) and `[AvaloniaFact]` / `[AvaloniaTheory]` (`Avalonia.Headless.XUnit`).
- `KeyboardNavigationHandler` is internal. Send keys with `window.KeyPress(Key, RawInputModifiers, PhysicalKey, null)`.
- `Bitmap.Save(path)` is obsolete. Use `Save(path, PngBitmapEncoderOptions.Default)`.
- `UniformGridLayout` (ItemsRepeater 12.0.0) is in `Avalonia.Layout`.
- `FuncDataTemplate` recycles only with `supportsRecycling: true`. `TextBox` uses `PlaceholderText`.
- Headless PNG capture needs `UseHeadlessDrawing=false`, `UseSkia`, and `ForceRenderTimerTick` before
  `CaptureRenderedFrame`.
- `HeadlessWindowExtensions.SetRenderScaling(scale)` tests layout rounding at 125 % and 150 %.
- A `MenuFlyout`'s presenter does not show items added to `Items` on `Opening`. Bind the menu to one list that is set
  before the presenter exists.
- A control that is hidden or disabled loses the keyboard's focus, and nobody has it: the next Enter presses the page's
  default button (`FocusPair` hands it on). A view model that raises properties one by one, while a worker changes the
  source, can show two states in one round and do this: take one snapshot per round (`UpdatesViewModel`, found as B-12,
  a test that failed one run in five).
- A template part that a `ControlTheme` selects by state (`^:disabled /template/ …`) stays subscribed to the control
  after the template is replaced, and keeps its whole old template alive (a theme switch leaks the old pack). Put such
  state looks into plain styles (`Themes/Base/States.axaml`).
- `UserControl.low` matches no view, since each view is a type of its own. A class selector for user controls is
  `:is(UserControl).low`.
- A panel whose children change places while its own wanted size stays the same can be measured and not arranged again. Call
  `InvalidateArrange()` at the end of `MeasureOverride` where that matters (`TitlePanel`).
- A theme drawn as a board: shoot the board (`docs/design/preview.js`) and the page at the same size and lay them side by side
  at 3x before handing over. Two pixels off is seen by the user.
- A part that Base hides (`IsVisible="False"`) never applies the next pack's template, so it keeps the old parts and with
  them the pack that left. Give it an empty template instead. Found by the memory test of a theme switch (MD-b part 2).
- Avalonia 12.2.2 draws a variable font at its default weight only: Medium looks regular and Bold is thickened by the
  renderer. Use one file per weight. A font list also passes over a memory collection asked for under another name than
  the face gives, without a word: compare the names when loading.
- Another font moves words by a pixel or more in buttons and fields (baseline and line height round differently).
  `TextCentreTests` has to run with it; the game's font gets paddings of its own (`ThemePack.Fit`).
- A dark gradient shows bands of one level. Noise laid over the finished picture does not remove them: draw it with
  Skia's dithering (`Themes/Endfield/PageGlows.cs`).
- Where the processor draws (no graphics card, as here and in the start benchmark), a gradient costs Skia about 30 ns a
  pixel with dithering, and a window is painted several times during a start. Cache what does not change, and measure a
  start with the theme (`Themes/Endfield/SoftwarePage.cs`, `docs/benchmarks/md-look.md`).
- A check that reads places first and takes the frame afterwards can see two layouts, because the frame runs waiting jobs
  (seen as a contrast failure only under load). Read the places again after the frame (`LookChecks.Contrast`).

## Avalonia 12.2.1: scrolling and resizing

Found while fixing the grid that lost its place on resize (ts-i9e.17, ts-t3o, ts-i9e.19.2).

- `ScrollViewer.Offset` keeps the value you asked for. An out-of-range `SetCurrentValue` looks clamped but applies again
  when the extent grows, so clamp to [0, Extent − Viewport] yourself.
- `EffectiveViewportChanged` fires in the middle of a layout pass, before a panel is arranged at its new size, while
  `ScrollViewer.Extent` is still old. `LayoutUpdated` is the safe point to set the offset.
- Setting `Window.Width` headlessly measures at the new width but arranges at the old size until the platform's resize
  arrives. To act like a user dragging the edge, call the headless window's `Resize(Size, WindowResizeReason.User)` by
  reflection: see `ResizeLikeUser` in `tests/Curio.App.Tests/FileGrid.cs`.
- A measure from above does not make a control arrange again. Rounding can give two widths the same arranged size, and
  then `ScrollViewer.Extent` stays stale (the main window at 175 %: 157 of 966 drag steps). `VirtualizingUniformGrid`
  calls `FindAncestorOfType<ScrollContentPresenter>()?.InvalidateArrange()` when its size changes. Keep that call.
- On Win32 a resize lays out inside `WM_SIZE`, and the `WM_PAINT` after it does not run layout queued since. An offset
  set in `LayoutUpdated` only queues the next pass, so one frame shows the old offset: flicker on every drag step.
  Unsubscribe, set the offset, then call `UpdateLayout()` at once. Headless `RunJobs` hides this. Test it with
  `FileGrid.CheckEachPaintedResize`.

## Tests on busy machines

- `dotnet test` runs the test projects at once, on CI's 4 cores too, so work on the thread pool that a test waits for can
  starve, and threads that spin without yielding make it worse. CI runs them one after another since 0.1.3 (`-m:1`), with
  the temp folder on the fast disk; a `dotnet test` on your own machine does not. A time limit in a race or stress test must check
  progress (time since the last event seen), not throughput (N items in T seconds). Found in the `JobSchedulerTests`
  cancel race (ts-ahp.32).
- A test that opens a library through a shell is an `[AvaloniaFact]` with `UiThreadDispatcher`. With
  `ImmediateUiDispatcher` a worker does the UI's work beside the test (seen as "The tasks argument included a null value"
  from `GridViewModel.CloseAsync`, rare and only on a busy machine). Such a test waits for a worker with `await`, never by blocking.

## Windows

- The bundled libvips draws SVG text through fontconfig. On a machine without a fontconfig cache the first text takes
  7 to 8 seconds, because it builds the cache. `SvgFontWarmUp` renders one tiny text SVG per process before any timed
  render (ts-ahp.31).

## Cloud sessions

- The git proxy only accepts pushes to the session's own branch. The next session sees your work, the backlog included,
  once that branch is merged into `main`.
- Put extra worktrees outside the repository: `git worktree add /home/user/wt/<name> -b <branch>`. Bring their commits
  back with `git cherry-pick`, then remove the worktree and the branch.
- CI's Windows is a Server with things the owner's PC has not: animation effects are off (a test that needs playback
  answers `SystemAnimations` itself), and git is set to `core.autocrlf=true` (a repository a test makes must ignore the
  machine's git settings, or a CRLF file looks changed). Found when CI ran again for the first time in weeks.
- .NET opens paths over 260 characters, libvips does not (seen as "unable to open for write" for a test picture with a
  long name). Read-only files (git's objects) stop `Directory.Delete`, and ECDSA says `PlatformNotSupportedException`,
  not `CryptographicException`, for a public key off the curve.
