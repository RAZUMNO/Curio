# MD-b Windows smoke checklist: the Silver Palace theme (about 10 minutes)

The theme was built and tested on Linux, so this list is about what only your PC can show: the window itself, dialogs,
scaling, and whether it looks right.

**Get the build, one of two ways.**

*Build it yourself* (the FFmpeg files you unpacked before are still the right ones):

```powershell
cd C:\Curio
git fetch
git switch claude/project-thread-tr219n   # after the pull request is merged: git switch main
git pull
dotnet publish src/Curio.App/Curio.App.csproj -c Release -r win-x64 -o artifacts/publish/win-x64
.\artifacts\publish\win-x64\Curio.exe
```

*Or download it:* GitHub → Actions → CI → latest green run on the branch → Artifacts → `Curio-win-x64`. (This needs
GitHub Actions to be running.)

**Use your test library, with copies only.** It should have a few hundred photos, some GIFs and videos, and two folders:
rename one to `Ελληνικά` and one to `日本の版画`.

## Picking the theme

1. **Settings** → **Appearance** → click the **Silver Palace** picture. Expected: all of Curio changes at once, the
   Settings window too. Click **Cancel**. Expected: the Curio theme is back, in the light or dark you had.
2. Choose **Light** in the Curio theme and **Save**. Pick **Silver Palace** and **Save**. Expected: **Light or dark** is
   grey, with a line saying why, and the header has no theme button. Close Curio and start it again. Expected: it opens
   in Silver Palace, with no flash of the other look. Pick **Curio**, **Save**. Expected: light again. Then go back to
   **Silver Palace**, **Save**.

## Window and dialogs

3. Drag the window by the raven, by the round ornament with the file count, and by the empty part of the gold band.
   Double-click each. Expected: it moves, and double-click maximizes and restores.
4. Hold the pointer over the maximize button, and move down towards **Add files** just under it. Expected: Windows' snap
   layouts appear and can be picked. **Add files** still works.
5. Open **Settings**, delete a tag (and cancel), and **Export…** on a folder (and cancel). Expected: the silver frame and
   its curls are whole, the window's corners look clean, with no dark or white slivers.
6. Look at the folder names `Ελληνικά` and `日本の版画`: in the sidebar, then open each. Expected: every letter shows, and
   the large title looks tidy even where the letters come from another font.

## Size, scrolling, memory

7. At 125 % or 150 % (**Settings → System → Display → Scale**), maximize. Expected: the sky and the gold band have no
   gap or hard seam, and text is sharp.
8. Scroll the whole grid with the wheel and by the scrollbar, with loops playing. Expected: as smooth as in the Curio
   theme.
9. Make the window narrow, then low (under 700 pixels). Expected: the round ornament goes and the count stands beside
   the title; in a low window the header is lower and has no raven. Nothing is cut off.
10. Start Curio in each theme, wait 2 minutes, and read **Memory (private working set)** for `Curio.exe` in Task
    Manager → **Details**. Expected: Silver Palace at most 25 MB more than Curio.

## The Curio theme, quickly

11. Back in **Curio**: drag a scroll bar, type in the search box and the tag box (the outline shows), open and close
    **More** on the right, and drag the slider of **Make a thumbnail…** (right click a video). Expected: all as before.

## Last look

12. Go through Silver Palace once more: the library, the Tags page, an empty Trash, the start page.
    **What looks wrong, unfinished or generated?** A colour, a spacing, an ornament, a word, something hard to read.

## Results

Report back: "MDb Silver Palace smoke: all pass", or the failing step numbers with a screenshot, plus:

| What | Your answer |
| --- | --- |
| Steps 3–5, window and dialogs | |
| Step 8, how scrolling felt | |
| Step 10, memory Curio / Silver Palace (MB) | |
| Step 12, what looks wrong, unfinished or generated | |
