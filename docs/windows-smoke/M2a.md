# M2a Windows smoke checklist: tags (about 40 minutes, optional checks extra)

> **The look has changed since this was written** (see `MDa.md`). What moved: the **Info** tab is
> the right side; **Tags**, **Inbox**, **All files** and **Trash** are tabs at the top; messages
> show beside the page's title, not at the bottom, and there is no status bar; tags on a file are
> chips (a right click or the menu key opens the menu); **Rating** is four buttons; the **Library**
> menu is behind the **Curio** logo; **Review** is a button at the top right; "Sort by" is the one
> sort button; on the **Tags** page the groups are words beside the filter box, and the chosen
> tag's buttons and rules are in a strip under the table.

**Get the build:** GitHub → Actions → CI → latest green run on the branch → Artifacts →
`Curio-win-x64`. In that run, the step **NativeAOT tag search self-test** must be green (it is
part of the Windows job). GitHub Actions is not available until the new year, so the build
appears once it runs again. Unzip it anywhere and run `Curio.App.exe`.

The M1 checklist (`M1.md`) has not been run yet either. Do it first if you can.

**Use copies only.** Never use the only copy of anything.

**Set up (before you start the clock):**

1. In `C:\curio-test`, make a folder `many` with copies of at least 500 photos (the one from M1
   will do) and a folder `extra` with copies of about 100 *other* photos.
2. For step 9 you need the Japanese keyboard: Windows **Settings** → **Time & language** →
   **Language & region** → **Add a language** → **Japanese**.
3. Start Curio, click **Create library…**, make a new folder `C:\curio-test\Tags library` and
   choose it. Drag `many` onto the window and click **Import**. Wait until it finishes.
4. Close Curio. Delete the files inside `C:\curio-test\Tags library\backups` (only that folder).
   Start Curio again and wait 2 minutes without touching it. Curio now makes a fresh backup of
   the library **without any tags**. Step 46 goes back to it.
5. In Task Manager → **Details**, read **Memory (private working set)** for `Curio.App.exe` and
   write it down ("memory before").

"Message" below means the small box Curio shows for a short time, sometimes with **Undo**.
Write your answers in the table at the end.

## Tag one file

6. Click **Inbox**, click one tile and press **T**. Expected: the cursor is in the box at the
   top of the **Info** tab ("Add tags, e.g. sky, artist:name").
7. Type `blue_sky` and press Enter. Expected: `blue_sky` appears under **general**.
8. Press Esc (twice if a list is open), click another tile, press **T** and type `blu`.
   Expected: a list offers `blue_sky` with "1 file". Press Down, then Enter. Expected: the tag
   is added. Then type `character:saber` and press Enter, and `saber_(fate)` and press Enter.
9. In the tag box, switch to Japanese (Win+Space; the taskbar should show "あ"). Type `sora`, press Space to
   get 空, then Enter. Expected: this first Enter only finishes the word; nothing is added yet,
   and the list shows "new general tag 空". Press Enter again. Expected: the tag is added.
   Type something again and press Esc while the word is still underlined. Expected: the word is
   dropped and the cursor stays in the box.
10. Still in Japanese input, click the search box at the top, type `sora`, press Space, then
    Enter. Expected: this Enter finishes the word, and the file from step 8 shows a moment later:
    the search box searches as you type, without another Enter.
    Switch back to English and clear the search box.
11. Click a tile, press **T**, type half a tag (`abc`), then press Alt+Right and Alt+Left.
    Expected: the next file and then the first one are selected; the cursor and `abc` stay in
    the box. Delete `abc`.

## Many files

12. Press Esc, click the first tile and press Ctrl+A. Press **T**, type `holiday` and press
    Enter. Expected: message "Added tags to 500 files." (your number).
13. Press Esc, then Ctrl+Z. Expected: `holiday` is gone again.
14. Select three tiles (Ctrl+click), one of them tagged earlier. Expected: the panel shows each tag with "all 3" or
    "1 of 3", with **Add to all** and ✕. Click **Add to all** on one. Expected: "all 3".

## Rules, renaming, merging

15. Click **Tags** in the sidebar, click `saber` (group character), click **Add synonym…**, type
    `artoria` and click **Add**. Expected: the list at the bottom shows "Synonym: artoria".
16. Click **Add parent…**, type `series:fate` and click **Add**. Expected: "Parent: series:fate".
17. Click `fate`, click **Add parent…**, type `character:saber` and click **Add**. Expected:
    "This would make a loop: …". Click **Cancel**.
18. Click **All files**, pick a file without `saber`, press **T**, type `artoria`, Enter.
    Expected: the panel shows `saber` under character, and `fate` under series, dimmed, with
    "from saber".
19. Back on **Tags**, click `saber` and click **Remove** beside the synonym and beside the
    parent. Click the file from step 18 again. Expected: it shows `artoria`, no `saber` and no
    `fate`. Press Ctrl+Z twice on the Tags page. Expected: both rules are back.
20. Give one file the tag `saberr` and another the tag `sunet` (two typos). On **Tags**, click
    `sunet`, press **F2**, type `sunset` and press Enter. Expected: it is renamed; the arrow keys
    still move in the tag list without clicking first.
21. Click `saberr`, click **Rename…** and type `character:saber`. Expected: "… already exists on
    … files." and "Merging moves its files and rules to …". Press Enter. Expected: nothing is
    merged ("Enter does not merge. …"). Click **Merge**. Expected: `saberr` is gone.
22. Press Ctrl+Z. Expected: `saberr` is back. Merge it again the same way.
23. Click any tag and press **Del**. Expected: a question, **Delete tag?**, with **Cancel**
    selected. Press Enter. Expected: nothing is deleted and you are back on the list.

## Rating, archive, the tag's menu

24. Click one tile; under the tags set **Rating** to **Explicit**. Expected: it stays chosen.
25. In **Inbox**, click a tile and press **A**. Expected: it leaves the Inbox, the next one gets
    the focus frame (it is not selected), and the message says "Archived 1 file." Click **Undo**. Expected: it is back.
26. Archive two selected tiles with **A**. Open **All files**, select them and press Shift+A.
    Expected: "Returned 2 files to the Inbox."
27. In **Inbox**, hold **A** down for 3 seconds. Expected: only one file is archived. Hold **A**
    again, and while holding it press Alt+Tab to another window; let go there. Come back, click a
    tile and press **A** once. Expected: it is archived (the key is not stuck).
28. Click a file with tags, then right-click one of its tags in the panel. Expected: a menu with
    **Add to search**, **Exclude from search**, **Rename…**, **Add synonym…**, **Add parent…**.
    Try **Exclude from search**. Expected: the search box holds `-` and the tag.
29. Right-click a tag → **Rename…**, then click **Cancel**. Expected: the window closes and the
    keyboard still works (press Tab and see where you are). If the cursor was in the tag box, it
    is back there and no list opens by itself.

## Search

30. In **All files**, type each of these and press Enter: `saber`, `-saber`, `blue_*`, `tags:0`,
    `rating:e`, `saber_(fate)`. Expected, in turn: files with saber; files without it; files
    with a tag starting `blue_`; files with no tags; the rated file; the file from step 8.
31. Type `saberr` and press Enter. Expected: no files, and a button "No tag saberr. Did you mean
    character:saber?". Click it. Expected: the saber files show.

## Copy and paste tags

32. Clear the search. Click a file that has several tags and press Ctrl+Shift+C. Expected:
    "Copied 3 tags." (your number). Paste into Notepad: one tag per line.
33. Select two other tiles and press Ctrl+Shift+V. Expected: "Added tags to 2 files."
34. In Notepad type `beach` and `artist:someone` on two lines, select both and press Ctrl+C.
    Select a tile in Curio and press Ctrl+Shift+V. Expected: both tags are on the file.

## Tags page and colours

35. Open **Tags**. Type `blu` in the filter box. Expected: only matching tags. Clear it, then
    change **Sort by** to **Files**.
36. Click the **artist** button under "Groups", pick another colour and click **Save**.
    Expected: "Group “artist” changed."
37. In Windows **Settings** → **Personalisation** → **Colours**, switch between **Light** and
    **Dark**. Expected: on the Tags page and in the tag panel every group name and tag is easy to
    read in both.

## Closing during a large edit

38. Open the Start menu, type `powershell`, open it, paste this line and press Enter. It puts
    200 test tags on the clipboard:
    `1..200 | ForEach-Object { "zz$_" } | Set-Clipboard`
39. In **All files** press Ctrl+A on the grid, then Ctrl+Shift+V. Expected: the status bar shows
    "Tagging … of … files".
40. While it counts, close the window. Expected: "Closing…" and the window closes within a few
    seconds.
41. Start Curio, open **Tags** and type `zz` in the filter box. Expected: 200 tags, each with the
    same number in **Files** (part of your files, or all of them if it finished first), in the
    order zz1, zz2, zz3 … zz200.
42. Scroll that list up and down fast. Expected: smooth, with no blank rows that stay blank.
43. Click the first row, press Ctrl+A and then **Del**. Expected: **Delete tags?** Click
    **Delete**. Expected: "Deleted 200 tags."

## Restoring a backup

44. Drag `extra` onto the window and click **Import**. Wait until it finishes.
45. At once, open the **Library** menu → **Restore a backup…**. Expected: a warning and a list of
    backups with date and size, with **Cancel** preselected.
46. Pick the backup made in step 4 (the earlier time) and click **Restore backup**. Expected:
    "Restored the backup …" and a banner that the library was restored from a backup. The tags
    are gone. Within a few minutes all photos, also those from `extra`, show again (some may be
    in the **Review** tab).
47. Open **Restore a backup…** again, pick the line "Replaced on …" and click **Restore backup**.
    Expected: your tags and rating are back, and so are the `extra` photos.

## Memory

48. Close Curio, start it again, wait 2 minutes, and read the memory as in step 5 ("memory
    after"). Expected: at most 20 MB more than before.

## Optional

49. Open **Trash** (put a file there first with **Del**) and click it. Expected: "Files in the
    Trash can't be tagged." and no ✕ buttons.
50. In **Inbox**, click a tag in the panel. If **All files** has more matches, the status bar
    shows "… more in All files". Click it.
51. Add a new tag `lonely` to one file and remove it with ✕. On **Tags**, click **Clear unused
    tags…**. Expected: a list of tags on no file, with `lonely`, all ticked. Press Enter:
    nothing is deleted.
52. Narrator (Ctrl+Win+Enter): Tab through the tag panel, then arrow through the Tags list.
    Expected: it reads the tag name, and on the Tags page also the group and file count.

## Results

Report back: "M2a smoke: all pass", or the failing step numbers with a screenshot, plus:

| What | Your answer |
| --- | --- |
| Step 9–10, Japanese input | |
| Step 29, where the cursor went | |
| Step 39–40, how long closing took | |
| Step 5, memory before (MB) | |
| Step 48, memory after (MB) | |
| Anything slow or confusing | |
