# MD-a Windows smoke checklist: the new look (about 20 minutes)

Run on Windows before the merge of 2026-12-27; what it found is fixed. The new look was built and tested on Linux, so this
list is about what only your PC can show: the window itself, dialogs, two screens, and whether it looks right.

**Get the build, one of two ways.**

*Build it yourself* (as in the thread "Test Curio locally on Windows"; the FFmpeg files you
unpacked then are still the right ones):

```powershell
cd C:\Curio
git fetch
git switch claude/project-thread-u0qfwk   # after the pull request is merged: git switch main
git pull
dotnet publish src/Curio.App/Curio.App.csproj -c Release -r win-x64 -o artifacts/publish/win-x64
.\artifacts\publish\win-x64\Curio.exe
```

*Or download it:* GitHub → Actions → CI → latest green run on the branch → Artifacts →
`Curio-win-x64`. Unzip it anywhere and run `Curio.exe`. (This needs GitHub Actions to be
running again.)

**Use copies only.** Never use the only copy of anything.

**Set up (before you start the clock):**

1. In `C:\curio-test`, make a folder `many` with copies of at least 500 photos (the one from
   M1 or M2a will do). Put a few GIFs and short videos in it, and two subfolders with some
   photos in each.
2. Make a folder `look` with copies of two photos that are **not** in `many`. In Paint, resize
   each to 50% and save it under a new name into a folder `small`.
3. In Curio, create a new library (for example `C:\curio-test\Look library`), or open your test
   library from before. Leave **Send originals to the Recycle Bin after import** unticked
   everywhere.

"Message" below means the strip with a coloured mark that shows beside the page's title.
Numbers show in your Russian format (`12 000`). Write your answers in the table at the end.

## The window

1. Start Curio. Expected: no Windows title bar above it. Three window buttons at the top right,
   the butterfly under a glass dome in the taskbar, and, before a library is open, **Create
   library…** with a thick outline. Open your library.
2. Drag the window by the empty part of the top row just left of the search box, then by the
   one between **Trash** and **Jobs**. Expected: the window moves both times. Right-click an
   empty part: Windows' own window menu (Restore, Move, Size, …) opens. Press Esc. Click a
   picture, then press **Alt+Space**: the same menu opens. Press Esc. Expected also: there is
   only one set of minimize, maximize and close buttons. Click the word **Curio**: the library
   menu opens. Press Esc.
3. Double-click an empty part of the top row, then double-click it again. Expected: maximized,
   then back to the old size.
4. Hold the pointer over the maximize button without clicking. Expected: Windows 11's snap
   layouts appear and Curio's own "Maximize" tip does not cover them. Pick one half, then
   drag the window away. Also try Win+Z.
5. With the window not maximized, resize it from all four edges and all four corners, including
   the top edge just above the three window buttons. Expected: every edge resizes, down to a
   smallest size; corners are rounded.
6. Click minimize, then bring it back from the taskbar. Click maximize and restore. Expected:
   the Windows animations you know from other apps, no Windows title bar at any moment, and
   the window back in its old size and place. Note it if the window jumps without them, or
   grows or shrinks by a little each time. Point at each window button: minimize and maximize
   light up, close turns red with a white cross (darker while held down), in the dark and the
   light theme, also in a dialog. Hold the mouse button on each, then move away before you let
   go: nothing happens, and no second, old-style Windows button appears under it. Make the
   window as small as it goes: it stops where it did before. Snap it to a half (Win+Left), then
   restore: nothing is cut off and no gap shows along the top edge. Expected also: the window
   has its shadow and round corners and, with **Settings → Personalisation → Colours → Show accent colour on title bars
   and window borders** on, the window's border is in your accent colour. All stay so after
   minimize and restore and after maximize and restore (maximized or snapped, the corners are
   square). Click another window: Curio's border turns grey.
7. Maximize. Expected: nothing is cut off at any edge, and the taskbar is still visible. Now
   turn on **Settings → Personalisation → Taskbar → Automatically hide the taskbar**. With
   Curio still maximized, move the pointer to the bottom. Expected: the taskbar comes up over
   Curio, and goes again when the pointer leaves it. Restore and maximize again: the same.
   Turn the setting off with Curio maximized. Expected: Curio ends at the taskbar's top, with
   nothing cut off and no thin line left along the bottom.
8. With two screens, one of them at 150% (**Settings → System → Display → Scale**): drag
   Curio from one to the other, and maximize it on each. Expected: text stays sharp, nothing is
   cut off, and it stays on that screen. (One screen only: set it to 150% and back.)
9. Look at the icon in the taskbar and in Alt+Tab, and at `Curio.exe` in Explorer with
   **View → Small icons**. Expected: the butterfly under the dome, clear at the small size, not
   a blank or a blur.

## Import and the library page

10. Click the small arrow beside **Add files**, choose **Add folder…** and pick `many`.
    Expected: the window behind gets darker and **Import files** opens, with **Recreate folders
    in Curio** ticked and **Import** outlined. Press Enter. Expected: the import starts.
11. While it runs, watch the sidebar. Expected: under **Folders** there is `many` (open its
    arrow), each with a small picture sticking out of the folder and a number. The numbers at
    **Inbox**, **All files** and in the folders grow without flickering, and beside the title a
    quiet line says "Importing … of …". You can scroll the grid meanwhile.
12. Look at the header and the right side. Expected: **Jobs** shows a turning ring while the
    import runs, and the right side shows **Jobs** with its progress and, at the end, the
    report. Press the back arrow at its top: the file information is there again.
13. Open **All files** and scroll fast from top to bottom and back, with the wheel and by
    dragging the scrollbar. Expected: smooth, also where many GIFs and videos are playing in
    view, and no tiles that stay empty.
14. Click one tile. Expected: a thick coloured frame with a tick corner; on the right the
    picture, the file name, the box **Add tags, e.g. sky, artist:name**, type, size, dimensions,
    date, and four rating buttons (**General**, **Sensitive**, **Questionable**, **Explicit**).
    Click a rating, then click it again: it goes on and off. Click **More**.
15. Ctrl+click two more tiles. Expected: a fan of three pictures and "3 files" on the right.

## Tags and messages

16. With the three still selected, press **T**, type `look_test`, press Enter. Expected: the
    message "Added tags to 3 files." beside the title, where you are looking. Click its
    **Undo** and press **T** again, add it again. Expected: it works.
17. Click one of the three tiles and press **A** (archive). Then, still in **Inbox**, click
    another tagged file and click the `look_test` chip on the right. Expected (as in step 50 of the M2a list):
    after the file count beside the title stands "1 more in All files" (your number) as a link.
    Click it. Expected: the archived file shows too. Clear the search box.
18. Click a tagged tile, click the tag box, press Tab once (the first tag chip gets the outline), and press
    the **Menu** key (or Shift+F10). Expected: a menu under that chip with **Add to search**,
    **Exclude from search**, **Rename…**, **Add synonym…**, **Add parent…**. Press Esc, then
    **Del**. Expected: the tag is taken off the file and the next chip (or the box) has the
    outline. Click the tile and press Ctrl+Z: the tag is back.

## A narrow window

19. Make the window as narrow as it goes. Expected: **Jobs**, **Review**, **Check**, the theme
    button and **Settings** are icons only, the right side is closed, and an **Info** button
    stands beside the sort button. Nothing is cut off at the right edge.
20. Click a tile, then **Info**. Expected: the right side opens over the tiles. In the tag box
    (take a file without `look_test`) type `loo`: a list of suggestions opens. Press Down and Enter. Expected: the tag is added
    and the right side stays open. Right-click a chip: its menu opens and the right side stays
    open. Press Esc to close the menu, then click on the grid: the right side closes. Open it
    again and close it with Esc.

## Tags page and dialogs

21. Make the window large again and click **Tags**. Expected: a table with coloured dots and
    groups. Scroll it fast by wheel and by the scrollbar: smooth, no wrong or blank rows.
    Click a tag. Expected: a strip below the table with the tag, **Rename…**, **Add synonym…**,
    **Add parent…** and **Delete…**.
22. **Step 23 of the M2a list again.** With the tag selected press **Del**. Expected: **Delete tag?**, a
    window with no Windows title bar over a darkened Curio. **Cancel** is filled and has a
    thick outline; **Delete** has a red border only. Press Tab: the outline and filling move to
    **Delete**. Press Tab again (back to **Cancel**) and press Enter. Expected: nothing is
    deleted.
23. Press **Del** again, drag the little window by its top, right-click its top (in the menu,
    **Minimize** is grey; press Esc), and close it with Alt+F4. Expected:
    only that window closes, Curio is bright again and the tag is still there.
24. Right-click a folder in the sidebar → **Rename**, change nothing and click **Cancel**.
    Right-click it → **Export…**. Expected: the outline is on **Choose…** (on **Export** if a folder is
    already filled in). Tab moves through
    the whole window in reading order and ends at the buttons. Press Esc.

## Review

25. Add both files of `look` (arrow beside **Add files** → **Add files…**) and **Import**. Then add
    both files of `small` the same way. Expected: the message says 2 are held for review and
    **Review** shows **2**.
26. Press **Review** and click the first item. Expected: "Looks like a file you already have",
    and the two pictures side by side. Click **Import anyway**, and at once click the second
    item and **Skip and delete copy**. Expected: no question (your files are still in `small`),
    and both leave the list. Press **Check**, then **Check library**. Expected: "No problems are
    recorded." The first file is in the grid, the second is not, and both are still in
    `C:\curio-test\small`.

## Settings, light and dark

27. Press **Settings**. Expected: four sections on the left: **Appearance**, **Library
    folder**, **Import and Trash**, **Grid and previews**. In **Grid and previews** open
    **Play in grid** and, with the list open, press Enter. Expected: no button is outlined
    while the list is open, Enter only picks a line, and the window stays open. Click
    **Cancel** (and **Discard** if asked).
28. **Settings** → **Appearance** → **Same as Windows** → **Save**. Now, with Curio open,
    change Windows: **Settings → Personalisation → Colours → Choose your mode** between
    **Light** and **Dark**. Expected: all of Curio changes within a second or two, also the
    header button's name ("Light theme" or "Dark theme"), and everything stays easy to read.
    Try it once with a Curio menu or the Settings window open.
29. Press the theme button in the header. Expected: it switches to the other look and its name
    is the one that is on. Close Curio and start it again. Expected: it opens in the look you
    chose, with no flash of the other one. Set **Same as Windows** again if you like.

## Memory and last look

30. Close Curio, start it again, wait 2 minutes and read **Memory (private working set)** for
    `Curio.exe` in Task Manager → **Details**. Write it down. Then scroll the whole grid,
    open a few files and read it again. (In M2a it was about 132 MB at rest and 186 MB after use.)
31. Empty the search box, open **Trash** (put a file there first with **Del**) and click the
    file. Expected: a **Restore** button beside the title, and at the bottom of the sidebar
    "Ctrl+R Restore" and "Del Delete permanently".
32. Go through the screens once more in both light and dark. **What looks wrong, unfinished or
    generated?** Anything: spacing, a colour, a word, a picture, something that feels slow or
    hard to find.

## Results

Report back: "MDa smoke: all pass", or the failing step numbers with a screenshot, plus:

| What | Your answer |
| --- | --- |
| Steps 2–8, the window (dragging, snap, edges, taskbar, two screens) | |
| Step 6, animations | |
| Step 13, how scrolling felt | |
| Step 22–23, was the chosen button obvious | |
| Step 30, memory at rest / after use (MB) | |
| Step 32, what looks wrong, unfinished or generated | |
| Anything slow or confusing | |
