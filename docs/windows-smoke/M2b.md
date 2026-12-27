# M2b Windows smoke checklist: folders and export (about 30 minutes, optional checks extra)

> **The look has changed since this was written** (see `MDa.md`). What moved: **Jobs** and
> **Review** are buttons at the top right, not tabs; the open folder is named in the page's title,
> with its parents, a **With subfolders** switch and ✕ (not before the search box); **Save this
> search** is in the title row; "Sort by" is the one sort button; messages show beside the title,
> not at the bottom; **New folder** is the **+** beside **Folders**.

**Get the build:** GitHub → Actions → CI → latest green run on the branch → Artifacts →
`Curio-win-x64`. GitHub Actions is not available until the new year, so the build appears once
it runs again. Unzip it anywhere and run `Curio.App.exe`.

The M1 and M2a checklists (`M1.md`, `M2a.md`) have not been run yet either. Do them first if
you can.

**Use copies only.** Never use the only copy of anything.

**You need:** a USB stick formatted as exFAT or FAT32 (with a few GB free), and one picture
saved from a website with your browser.

**Set up (before you start the clock):**

1. In `C:\curio-test`, have a folder `many` with copies of at least 500 photos (the one from
   M2a will do). Copies of a few videos in it too make the export steps easier.
2. Open PowerShell, paste these lines and press Enter. They make a small folder tree:
   ```powershell
   cd C:\curio-test
   mkdir art\Fate\Saber, art\Landscapes -Force
   $p = Get-ChildItem many -File
   $p | Select-Object -First 20 | Copy-Item -Destination art
   $p | Select-Object -Skip 20 -First 20 | Copy-Item -Destination art\Fate
   $p | Select-Object -Skip 40 -First 20 | Copy-Item -Destination art\Fate\Saber
   $p | Select-Object -Skip 60 -First 20 | Copy-Item -Destination art\Landscapes
   mkdir out, out2, out3, out4, elsewhere, junction -Force
   ```
3. In your browser, save one picture from a website into `C:\curio-test\art\Fate`. Do not take
   it from your own disk: Windows must remember that it came from the internet.
4. Start Curio, click **Create library…**, make a new folder
   `C:\curio-test\Folders library` and choose it.

"Message" below means the small box Curio shows for a short time, sometimes with **Undo**.
Exports are shown on the **Jobs** tab on the right. Write your answers in the table at the end.

## Importing folders

In steps 5 to 7, photos that look like one Curio already has wait on the **Review** tab on the
right and are not in the folders yet: the counts are then lower by that number.

5. In Explorer, drag the folder `art` onto the Curio window. Expected: the import window shows
   **Recreate folders in Curio**, ticked. Click **Import**. Expected: in the sidebar under
   **Folders** there is `art`; its arrow shows `Fate` and `Landscapes`, and `Saber` under `Fate`.
6. Click `art`. Expected: all the files (81), and "in art" before the search box. Right-click
   `art`, untick **Include subfolders**. Expected: only 20 files. Tick it again.
7. Clear the folder with ✕ before the search box. Type `folder:art/Fate` and press Enter.
   Expected: the files of `Fate` and `Saber` (41). Type `folder:Fate` and press Enter.
   Expected: no files and a button "No folder Fate. Did you mean …?" naming the `Fate` inside
   `art`. Click it. Expected: the same 41 files. Clear the search box.
8. Click `Landscapes`, then drag `many` onto the window. Expected: the import window also shows
   **Put into Landscapes**, ticked. Untick **Recreate folders in Curio** and click **Import**.
   Expected: the other photos appear in `Landscapes`; photos Curio already had are added to it
   too, without a second copy. No folder `many` is made.

9. Make a folder `C:\curio-test\again` with copies of at least 500 other photos, none of them
   in `many` (Curio must not have them yet: files it has are imported too fast, and copies of
   one file count once). Click **All files**, drag `again` onto the window, tick
   **Recreate folders in Curio** and click **Import**. As soon as `again` is in the sidebar, and
   while the **Jobs** tab still counts, rename it to `Once more`. Expected: when the import is
   done, there is no folder `again`, and `Once more` has every different photo of `again`, less
   those waiting on the **Review** tab. (If it is done before you can rename, try again with
   more new photos and another folder name.)

## Folders by hand

10. Click **All files**, select five tiles and drag them onto `Saber` (open the arrows by
   holding the tiles over a closed folder). Expected: a small label with the number follows the
   pointer, a closed folder opens after a moment, and the message "Added 5 files to art/Fate/Saber."
   with **Undo**. (If some were in it already, the number is smaller.)
11. Drag a few tiles again and, still holding the button, press **Esc**. Expected: nothing is
    added, and the label disappears.
12. Select two tiles and press **F**. Type `art/Fate/Rin`. Expected: the last row reads
    "Create art/Fate/Rin". Press Enter. Expected: the folder is made and holds two files.
    Press Ctrl+Z. Expected: the folder and the two entries are gone again.
13. Click `Saber` (a folder without subfolders). In **Sort by**, choose **My order**. Drag one
    tile between two others. Expected: a line shows the place, and the tile moves there.
14. Still in **My order**, click `Landscapes` and choose **My order** again. Drag a tile and
    hold it near the bottom edge of the grid. Expected: the grid scrolls by itself, faster
    closer to the edge. Drop it lower down, then scroll back up. Then drag a tile, press **Esc**
    while the grid is scrolling. Expected: the scrolling stops and nothing moves.
15. Make the window short, so that the folder list needs scrolling. Drag a tile to the bottom
    edge of the folder list. Expected: the list scrolls. Press **Esc**. Make the window tall
    again.
16. In `Saber`, select a tile and press Shift+Del. Expected: it leaves the folder, with
    **Undo**, and is still in **All files**. Press Ctrl+Z.
17. Click **New folder** (beside **Folders**), name it `Keep` and click **Create**. Drag it onto
    `art` in the sidebar. Expected: it is inside `art`. Press F2 on it and rename it. Press
    **Del** on `art`. Expected: **Delete folder?**, saying no file is deleted. Click **Delete**,
    then **Undo**. Expected: the whole tree is back with its files.

## Smart folders

18. Click `art`, type `type:image` and press Enter. Click **Save this search**. Expected: the
    window shows the whole search, starting with `folder:art`. Name it `Art pictures` and click
    **Save**. Expected: it is listed under **Smart folders**.
19. Click **All files**, clear the search box, then click `Art pictures`. Expected: the same
    search and files as before.
20. Rename the folder `art` to `Art work`, then click `Art pictures` again. Expected: the search
    box says `folder:"Art work"`, followed by `type:image`, and the same files show.

## Export

21. Click the picture you saved from the website (it is in `Art work` → `Fate`), add a tag to it
    with **T**, press Enter, then **Esc**, then Ctrl+E (it works only with the focus on the
    tiles). Click **Choose…** and pick `C:\curio-test\out`. Tick
    **Write a text file with tags** and click **Export**. Expected: the message "The export has
    started.", then "Export finished: …" with **Open folder**. In `out`: the picture, and a
    `.txt` file of the same name with the tag.
22. In Explorer, right-click that exported picture → **Properties**. Expected: at the bottom a
    security note with **Unblock**, as on the file you saved from the browser.
23. Right-click `Art work` → **Export…**, choose `out2`, leave **Include subfolders** ticked,
    put `{number} {name}` in **Name pattern** and click **Export**. Expected: real folders
    `Fate`, `Fate\Saber` and `Landscapes` in `out2`; `Art work`'s own files directly in `out2`.
    Export again to `out2`. Expected: "already there" in the report, and no new files.

## A junction inside the export folder

24. In PowerShell:
    `New-Item -ItemType Junction -Path C:\curio-test\junction\Saber -Target C:\curio-test\elsewhere`
25. Right-click `Fate` → **Export…**, choose `C:\curio-test\junction`, click **Reset**, click
    **Export**. Expected: the files of `Fate` are written; those of `Saber` are listed as
    failed, "Its folder leads out of the export folder, or into the library."
    `C:\curio-test\elsewhere` stays **empty**.

## Long paths

26. In PowerShell (it makes a folder path of about 200 characters and copies it):
    ```powershell
    $d = "C:\curio-test\long"
    1..6 | ForEach-Object { $d = "$d\" + ('x' * 29) }
    mkdir $d -Force | Out-Null
    $d | Set-Clipboard
    ```
27. Select a few tiles, press Ctrl+E, **Choose…**, paste the path into the address bar of the
    folder window, press Enter and choose it. Put `{hash}` in **Name pattern** and click
    **Export**. Expected: all are written, with shortened names, and you can open them.
28. In PowerShell: `$d = "$d\" + ('x' * 29); mkdir $d -Force | Out-Null; $d | Set-Clipboard`.
    Choose that folder in the export window. Expected: "The path of that folder is too long."
    and **Export** is greyed out. Click **Cancel**.

## Export during an import, and closing

29. In PowerShell, make copies to import:
    `mkdir C:\curio-test\more; 1..3 | ForEach-Object { $i = $_; Get-ChildItem C:\curio-test\many -File | ForEach-Object { Copy-Item $_.FullName "C:\curio-test\more\$i-$($_.Name)" } }`
    Then drag `more` onto the window and click **Import**.
    Curio knows these photos, so this can be quick. If it ends before you get to the next step,
    import a folder of photos that Curio does not have yet instead.
30. While it runs, click **All files**, click a tile, press Ctrl+A, then Ctrl+E, choose
    `out3`, click **Reset** and **Export**. Expected: both run; the **Jobs** tab shows "Exporting … of …".
31. Export everything again (click **All files**, click a tile, press Ctrl+A, then Ctrl+E),
    to `out4`. While it counts, close the window. Expected: "Closing…"
    and the window closes within a few seconds. Start Curio again. Expected: the export goes on
    and finishes. In PowerShell:
    `Get-ChildItem C:\curio-test\out4 -Recurse -Filter "~curio-*"` — Expected: nothing.
    (If the export finishes before you can close the window, export to a new empty folder again
    and close sooner.)

## Pulling out the stick

32. Plug in the stick and make a folder `curio` on it. Click **All files**, click a
    tile, press Ctrl+A, then Ctrl+E, choose
    that folder and click **Export**. While the **Jobs** tab counts, pull the stick out.
    Expected: the message "The export to curio is paused: that folder is not there." with
    **Show jobs**, and on that export, "Paused: the export folder is not there." with
    **Continue** and **Cancel**.
33. Leave it paused. Select a few tiles and export them to `out`. Expected: "The export has
    started." and it finishes while the first one stays paused.
34. Plug the stick in again (same drive letter) and click **Continue**. Expected: it finishes;
    no file is twice on the stick and no `~curio-…` file is left.

## Optional

35. **A file over 4 GB (FAT32 stick only, at least 5 GB free):** in PowerShell
    `mkdir C:\curio-test\big; fsutil file createnew C:\curio-test\big\big.bin 4500000000`,
    drag `big` into Curio, import, select that file and export it to the stick. Expected: it is
    listed as failed: "It is too large for that drive's format (FAT32 drives take files up to
    4 GB)." The export ends; it does not stay paused.
36. **A drive letter that leads into the library:** in Command Prompt
    `subst X: "C:\curio-test\Folders library"`. In the export window choose `X:\`. Expected:
    "Choose a folder outside the library." and **Export** is greyed out. Then `subst X: /D`.

## Results

Report back: "M2b smoke: all pass", or the failing step numbers with a screenshot, plus:

| What | Your answer |
| --- | --- |
| Step 10–15, how dragging felt (label, line, scrolling, Esc) | |
| Step 22, was **Unblock** there | |
| Step 31, how long closing took | |
| Step 32–34, what the stick showed | |
| Step 35, the text of the failure (if tried) | |
| Anything slow or confusing | |
