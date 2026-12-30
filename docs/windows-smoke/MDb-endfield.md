# MD-b Windows smoke checklist: the Arknights: Endfield theme (about 10 minutes)

The theme was built and tested on Linux, so this list is about what only your PC can show: the window itself, dialogs,
scaling, the downloaded font, and whether it looks right.

**Get the build.** GitHub → Actions → CI → the latest green run on the branch `claude/project-thread-5dv5yr` (after the
pull request is merged: on `main`) → Artifacts → `Curio-win-x64`. Unzip it into a new folder and start `Curio.exe` there.

**Use your test library, with copies only.** It should have a few hundred photos, some GIFs and videos, and two folders.
The question about the game's font comes only once per PC. It does not come either if it was answered before, or if the
font's button in **Settings** was ever used. Then, in step 4, use **Download font** in **Settings** for the test without
network. If the font is already downloaded (Settings shows **Remove** under the themes), remove it first.

## Picking the theme

1. **Settings** → **Appearance** → click the **Arknights: Endfield** picture. Expected: all of Curio changes at once, the
   Settings window too. Click **Cancel**. Expected: your old theme is back.
2. Pick it again and, under **Light or dark**, try **Light**, **Dark** and **Same as Windows**. With the last one, change
   Windows' own colour mode. Expected: Curio follows each time, and no ring, dot, line or tile stays in the old look.
3. Press **Tab** until the outline is on **Light or dark**, then use the arrow keys. Expected: you can always see which
   choice has the keyboard.

## The game's font

4. Turn the network **off** (Wi-Fi or cable). Choose **Dark**, leave Endfield picked, **Save**. Expected: a question
   **Download the game's font?** with **Download font**, **Use Google Sans** and **Read Huawei's licence**. Click
   **Download font**. Expected: a message that the font could not be downloaded, and Curio stays usable in Google Sans.
5. Turn the network **on**. **Settings** → **Appearance**: click **Try again** (or **Download font**). Expected: the font
   changes at once. Headings are a little heavier than the other words, evenly drawn and not blurred. The words
   stand in the middle of buttons, fields and the header at your Windows scale, and nothing is cut off.
6. Pick **Curio**, then **Arknights: Endfield** again, **Save**. Expected: Curio has its own font, Endfield has the
   game's again, without a question. Close Curio and start it. Expected: it opens in Endfield with the game's font, with
   no flash of another look, and about as fast as in the Curio
   theme (on Linux it starts more slowly).
7. **Settings** → **Remove**, while Endfield shows. Expected: every word changes back to Google Sans at once, with no
   error. **Download font** again.

## Window, dialogs, pages

8. Drag the window by the **CURIO** plate and by the empty black part of the header. Double-click each. Expected: it
   moves, and double-click maximizes and restores. Hold the pointer over the maximize button: Windows' snap layouts
   appear.
9. Open **Settings**, delete a tag (and cancel), and **Export…** on a folder (and cancel). Expected: the dialogs have a
   yellow band, and the window's corners look clean.
10. On a real screen, look at the dark page behind the sidebar and the grid. Expected: the dark colours and soft glows
    run smoothly, with **no stripes or bands**.
11. **Tags** page: choose several rows with Ctrl and Shift. Expected: every chosen row is clearly told apart and readable.
12. Open an empty Trash, then **Library** → **Close library** for the start page. Expected: the drawn **CURIO** lettering
    in the middle of the round screen, and no dots behind the words. Open the library again.

## Size and scrolling

13. At 125 % or 150 % (**Settings → System → Display → Scale**), maximize. Expected: the header has no gap, thin lines
    are sharp.
14. Make the window narrow, then low (under 700 pixels). Expected: the buttons of the header's lower row become round
    discs, the places lose their names, the low header is shorter. Nothing is cut off or overlaps.
15. Scroll the whole grid with the wheel and by the scrollbar, with loops playing. Expected: as smooth as in the Curio
    theme.

## Last look

16. Go through the theme once more, dark and light. **What differs from the game**, and what looks wrong, unfinished or
    generated? A colour, a spacing, a shape, a word, something hard to read.

## Results

Report back: "MDb Endfield smoke: all pass", or the failing step numbers with a screenshot, plus:

| What | Your answer |
| --- | --- |
| Steps 4–7, the font | |
| Step 6, does it start more slowly than in Curio | |
| Step 10, bands on the dark page | |
| Step 15, how scrolling felt | |
| Step 16, what differs from the game, what looks wrong | |
