# TD Windows smoke checklist: delete from the Trash (about 10 minutes)

In the Trash, Curio can now delete the selected files, or everything, for good, and give the disk space back at once.
**Run on Windows on 2026-12-28 by RAZUMNO: all steps passed.** It was built and tested on Linux, so this list is about what
only your PC can show.

**Get the build.** GitHub → Actions → CI → the latest green run on the branch `claude/project-thread-u0oa60` (after the
pull request is merged: on `main`) → Artifacts → `Curio-win-x64`. Unzip it into a new folder. Don't start it before the
set-up below is done.

**Use a copy of a library, never the real one.** What you delete here is gone for good.

**Set up (before you start the clock):**

1. Close Curio. In File Explorer, copy your whole library folder to a new place on the same drive, for example
   `C:\curio-test\Delete library`. A small library is best, because step 7 reads every file in it.
2. Start the Curio you have now and open **the copy** (the Curio menu → **Open another library…**). Then
   **Settings…** → **Library folder**, and look at both folders:
   - **Files folder** must be inside the copy. If it shows any other place, it is your real files: **stop**, delete
     nothing, and write that down.
   - **Backup folder** must be empty (the default) or inside the copy. If it is not, empty the field and save.
3. Close Curio and start `Curio.exe` from the folder you unzipped. Expected: it opens the copy. Check the files folder
   once more, as in step 2.
4. Import into the copy a few photos and **three videos** that are not in it yet. Make one video large (500 MB or more)
   and the other two any size.

"Message" means the strip with a coloured mark that shows beside the page's title. Sizes show in your own number format.

## One file, and its space

1. In **Inbox**, click the large video and press **Del**. Expected: no question, and "Moved 1 file to the Trash."
2. In File Explorer, open **This PC**, right-click the drive of the copy → **Properties**, write down **Free space** and
   close the window.
3. Open **Trash**. Expected: beside the title **Restore**, **Delete permanently** and **Empty Trash**; at the bottom of
   the sidebar "Ctrl+R Restore" and "Del Delete permanently". Click the large video and **hold Del** for a second.
   Expected: one question, **Delete permanently?**, "1 file will be deleted for good. This frees … and can't be undone.",
   with **Cancel** marked.
4. Press **Enter**. Expected: the question closes and the video is still there.
5. Click the button **Delete permanently**, and in the question **Delete permanently**. Expected: the video is gone, and
   "Deleted 1 file for good. … freed." Open the drive's **Properties** again. Expected: the free space is larger than in
   step 2 by about the size of the video (other programs change it a little).

## A file that another program holds

6. In **Inbox**, move a second video to the Trash with **Del**. In File Explorer, open the copy, then `files`, then
   `.trash`. Find that video (its name is a long row of letters and digits; go by its type and size). Hold **Shift**,
   right-click it → **Copy as path**. Open **PowerShell** and type this line, pasting the copied path (with its quotes)
   where it says `PATH`:

```powershell
$hold = [System.IO.File]::Open(PATH, 'Open', 'Read', 'Read')
```

   Expected: no error. PowerShell now holds the video open, as a program that is playing it would, and Windows does not
   let anyone delete it. Leave the window open. In Curio's **Trash**, click the video, press **Del** and confirm.
   Expected: the video leaves the grid, and "Deleted 1 file for good. 0.0 KB freed. 1 file is still on the disk, because
   another program may be using it. Curio looks at it again when it next checks the library." The file is still in `.trash`.

   If the file went anyway, the message says instead how much was freed. That is right too: write it down and go on.

7. In PowerShell, type `$hold.Close()`. In Curio, press **Check** at the top, then **Check library**, and wait for
   "Check finished." Expected: the file is gone from `.trash` (press F5 in File Explorer).

## A file that was already held when you deleted it

8. In **Inbox**, click the third video. In the panel on the right, open **More**, and under **Known hashes** press
   **Copy** beside **SHA-256**. In File Explorer, open the copy, then `files`, then the folder named like the first two
   characters of what you copied (paste it into Notepad to see them). The video is the file whose name is what you copied.
   Hold **Shift**, right-click it → **Copy as path**, and in PowerShell type the line of step 6 with this path. Only then,
   in Curio, click the video and press **Del**. Expected: "Moved 1 file to the Trash.", and the file is still in that
   folder under `files`.
9. In **Trash**, click the video, press **Del** and confirm. Expected: the video stays in the Trash, and "1 file was not
   deleted, because it could not be moved. Another program may be using it: close that program and try again." In PowerShell, type `$hold.Close()`.
   In Curio, delete the video again. Expected: it is gone, "Deleted 1 file for good. … freed.", and the file is neither
   under `files` nor in `.trash` (press F5 in File Explorer).

## Undo after a delete

10. In **Inbox**, select two photos and press **Del**. Open **Trash**, right-click one of the two → **Delete
    permanently**, and confirm. Press **Ctrl+Z**. Expected: the other photo leaves the Trash and is back in **Inbox**. The
    deleted one does not come back, and there is no error.

## Empty Trash

11. In **Inbox**, move two or three photos to the Trash. In **Trash**, type `type:video` into the search box, so that the
    photos are hidden. Expected: "Nothing matches this search." (unless older videos are in the Trash), and **Empty
    Trash** can still be pressed.
12. Click **Empty Trash**. Expected: **Empty the Trash?**, with the number and size of **all** files in the Trash and at
    the end "This includes files that your search is not showing." Press **Enter**. Expected: nothing is deleted.
13. Click **Empty Trash** again and confirm with **Empty Trash**. Expected: "Deleted … files for good. … freed." Clear
    the search box. Expected: "The Trash is empty.", and **Empty Trash** is grey.

Afterwards, open your real library again (the Curio menu → **Open another library…**). You can then delete the copy.

## Results

Report back: "TD smoke: all pass", or the failing step numbers with a screenshot, plus:

| What | Your answer |
| --- | --- |
| Set-up step 2: were both folders inside the copy? | |
| Step 2 and 5: free space before and after, and the video's size | |
| Steps 3–4: one question, and did Enter cancel? | |
| Step 6: the message, and did the file stay in `.trash`? | |
| Step 7: was the file gone after the check? | |
| Step 8: was the video still under `files` after Del? | |
| Step 9: the message, and was the file gone after the second delete? | |
| Step 10: did only the other photo come back? | |
| Step 12: the question's words | |
| Anything slow, confusing or wrong-looking | |
