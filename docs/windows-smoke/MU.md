# MU Windows smoke checklist: installer and updates

Part 1 was run on Windows on 2026-12-27, part 2 on 2026-12-28: all as expected but steps 5 (the message was gone after
step 4: fixed in 0.1.2) and 10 (its text was wrong, see there), and part 3 the same day: all as expected. All of it was built and tested on
Linux, where there is no setup file to run, no Task Manager and no real update, so this list is about what only your PC
can show.

It has three parts. **Part 1** (about 20 minutes, plus the build) was done on the branch, before the pull request was
merged. **Part 2** (about 30 minutes) is done later, when the code is public and versions 0.1.0 and 0.1.1 exist.
**Part 3** (5 minutes) goes from 0.1.2 to 0.1.3.

"Message" below means the strip with a coloured mark that shows beside the page's title. "The Curio menu" is the menu
that opens when you click the word **Curio** at the top left. Write your answers in the table at the end.

## Your libraries

**Use copies only for testing.** Never use the only copy of anything.

Your real library needs nothing from you: Curio 0.1.0 opens it, makes a backup of it first, and you do not have to make
it again. One exception: a library that was last opened by a Curio from before 2026-12-23 (database version below 7) is
refused, with "This library was made by an early test version of Curio and can't be opened any more." Its files stay
where they are.

The installed Curio finds your settings and opens the library you had open last, also when that is your real one. If
you want it to start with a test library, open the test library in the old Curio and close it, before step 2.

## Part 1: before the code is public

### Make the setup file

1. You need PowerShell 7. In a PowerShell window, type `pwsh`. If it is not found:
   `winget install Microsoft.PowerShell`, then close the window and open a new one. The C++ build tools you have
   already, and the FFmpeg files in `C:\Curio\artifacts\ffmpeg` from your earlier build are still the right ones.
2. Close Curio. The script below deletes the folder `C:\Curio\artifacts\publish\win-x64`, from where you have started
   Curio until now, and everything in it. If you ever made a library inside that folder, move it out first. Then:

```powershell
cd C:\Curio
git fetch
git switch claude/project-thread-xzafa9   # after the pull request is merged: git switch main
git pull
pwsh ./scripts/release.ps1 -Version 0.1.0 -Phase Build -Trial
```

   Expected: it builds for several minutes and ends with "Built 0.1.0 into artifacts/release/0.1.0" and "A trial: it
   is neither signed nor uploaded." (On the way it puts one small file of its own into the Recycle Bin.) The setup file
   is `C:\Curio\artifacts\release\0.1.0\Curio-Setup.exe`. If it stops with a line that begins `release:`, copy that line
   and stop here.

**A trial copy gets no update**: there is no released version yet, and a trial built before the signing keys were in Curio
accepts none at all. You may go on using it; part 2 replaces it.

### Install

3. Double-click `Curio-Setup.exe`. Expected: no questions, no request for administrator rights, and Curio starts.
   Windows will probably show no warning, because you made the file yourself. If "Windows protected your PC" appears,
   click **More info**, then **Run anyway**, and write that down.
4. Expected: Curio opens the library you had open last, by itself, and looks as you had set it.

### The name "Curio"

5. Expected "Curio", and nowhere `Curio.App`, in each of these:
   - the window: point at its button in the taskbar, and look in Alt+Tab;
   - **Task Manager** → **Processes**;
   - the **Start menu** (search for "Curio"). There is no icon on the desktop;
   - **Settings** → **Apps** → **Installed apps**: "Curio", version 0.1.0.
6. Right-click `Curio-Setup.exe` → **Properties** → **Details**: write down what it says. Then press Win+R, type
   `%LOCALAPPDATA%\CurioApp\current`, and look at the properties of `Curio.exe` there. Expected under **Details**:
   **File description** "Curio", **Product name** "Curio", **Product version** "0.1.0" with nothing after it.

### The backup before a new version

7. Open a copy of a library you made before today's build (not a new one). Then the Curio menu →
   **Restore a backup…**. Expected: one line reads **Before Curio 0.1.0,** with today's date and time. Click
   **Cancel**, so that nothing is restored.

### The Updates section and the start page

8. The Curio menu → **Settings…** → **Updates**, the last section. Expected: "Curio 0.1.0"; **Get updates
   automatically** ticked, with "Looks once a day on GitHub. A new version is installed when you close Curio.";
   **Get test versions too** not ticked, with "They come first and are less tested."; then "Not checked yet." and a
   **Check now** button.
9. Click **Check now**. Expected: "Checking…", then **"GitHub had a problem. Try again later."** This is the right
   answer for now: the code is still private, so GitHub says that there is nothing there. ("GitHub could not be reached.
   Check the internet connection." would mean that your PC did not get through to it.) Close Settings.
10. The Curio menu → **Close library**. Expected: under the two buttons of the start page, quietly, "Curio 0.1.0", the
    state of the updates and **Check for updates**. Click it: the same answer as in step 9.

### Folders that uninstalling would delete

11. On the start page click **Create library…**, go to `%LOCALAPPDATA%\CurioApp` (type that into the address bar of
    the window), make a new folder `inside` there and choose it. Expected: "This folder is inside Curio's own program
    folder, which is deleted when Curio is uninstalled. Choose another folder." Nothing is made in it.
12. The same through two other names for that folder. Press Win+R, type `cmd`, and enter:

```
mkdir C:\curio-test
mklink /J C:\curio-test\jump "%LOCALAPPDATA%\CurioApp"
subst X: "%LOCALAPPDATA%\CurioApp"
```

    (If `mkdir` says that the folder is there already, or drive X: is taken, that is fine; take another free letter for
    X:.) In Curio, **Create library…** and choose `C:\curio-test\jump\inside`, then once more and choose `X:\inside`.
    Expected: the same sentence both times. Then, in the black window, remove the two names again:

```
rmdir C:\curio-test\jump
subst X: /d
```

13. Open your test library. **Settings…** → **Library folder** → **Backup folder**: type the full path
    `C:\Users\<your user name>\AppData\Local\CurioApp\backups`. Expected: "This folder is deleted when Curio is
    uninstalled. Choose another one.", and it cannot be saved. Close Settings and choose **Discard**.

### Size, uninstall, and install again

14. Right-click the folder `%LOCALAPPDATA%\CurioApp` → **Properties** and write down **Size**.
15. Close Curio. **Settings** → **Apps** → **Installed apps** → Curio → **Uninstall**. Expected: the folder
    `%LOCALAPPDATA%\CurioApp` is gone (if something is left in it, write down what). Still there: the folder
    `%LOCALAPPDATA%\Curio` with `settings.json`, your test library and your real library, with everything in them.
16. Double-click `Curio-Setup.exe` again. Expected: Curio starts and opens the same library as before, with the same
    settings.

## Part 2: with 0.1.0 and the test version 0.1.1

Do this when the code is public and version 0.1.0 is on the releases page, and once 0.1.1 is out as a test version.
**Uninstall the trial copy of part 1 first.** Your settings and libraries stay.

To get an update again after you had one, **go back** to 0.1.0 (step 6), then tick **Get updates automatically**
again (going back switches it off) and click **Check now**.

When an update has installed as you closed Curio, **start the new version once before you go back**. Else 0.1.0 takes it
that the update failed: it says "Curio 0.1.1 could not be installed. You still have 0.1.0." and does not install it when
you close it.

1. Download `Curio-Setup.exe` of 0.1.0 from the releases page in your browser and start it. Expected: "Windows
   protected your PC", because the publisher is unknown to Windows. **More info**, then **Run anyway**. Curio starts
   with your settings and your last library. The name is "Curio" everywhere, as in steps 5 and 6 of part 1.
2. **Settings…** → **Updates** → **Check now**. Expected: "Up to date. Last checked today at …" (your time format).
3. Tick **Get test versions too**. Expected: "Downloading Curio 0.1.1, … %", then "Curio 0.1.1 is ready." with
   **Restart now** beside **Check now**. Close Settings: the message "Curio 0.1.1 is ready." has **Restart now**,
   **What's new** and ✕. Close your browser, then click **What's new**: it opens the release's page in your browser.
   **Leave that browser open** until step 5 is done: a browser that Curio started must not stop the update.
4. Untick **Get test versions too**. Expected: the message goes away and Settings says "Up to date. …". Tick it again:
   the version is downloaded again, and from 0.1.2 on the message comes back too.
5. **Restart now.** First change a setting (for example under **Import and Trash**), do not save, and under
   **Updates** press **Restart now**. Expected: Curio asks whether to discard the change. Click **Cancel**: nothing is
   installed.
   Now close Settings, discard, and press **Restart now** again. Expected: Curio closes, a small progress window of the
   update appears **in front**, and Curio starts again by itself with the same library. No warning of Windows at any
   moment, and no error. Settings says "Curio 0.1.1", and **Restore a backup…** lists **Before Curio 0.1.1**.
6. **Going back.** Follow [going back to an older version](../going-back.md) to 0.1.0. Expected: Curio 0.1.0, your
   settings, and your library opens (0.1.1 did not change its format, so no restore is needed). Note anything the setup
   file asks.
7. **By closing.** Get 0.1.1 ready: tick **Get updates automatically** again, click **Check now** and wait for "Curio 0.1.1 is ready.",
   and close the window with ✕. Expected: the small progress window, and Curio does **not** start again. Start it: it
   is 0.1.1. Go back.
8. **During an import.** Get 0.1.1 ready, start an import of a large folder (copies) into a test library, and press
   **Restart now** while it runs. Expected: Curio restarts as 0.1.1, the import goes on by itself and finishes with
   the right number of files. Go back.
9. **Two windows.** Start Curio twice. The second says "This library is open in another window or in another app
    instance. Close it there and try again."; open another test library in it. Get 0.1.1 ready. Press **Restart now**
    in one window. Expected: "Close the other Curio window first.", and nothing closes. Close one window with ✕:
    nothing is installed and the other goes on working. Close the last one: now it installs. Start Curio once, so that
   0.1.1 has run, and go back.
10. **Started again while it updates.** Get 0.1.1 ready, close Curio, and at once start it from the Start menu.
    Expected: it opens no library while the update runs. It may say "Curio is being updated…" and then open it, or the
    update stops this copy and its window vanishes. Then start Curio once more: it is 0.1.1, with your library. Go back.
11. **No network.** Turn the network off and click **Check now**. Expected: "GitHub could not be reached. Check the
    internet connection." Turn it on, get 0.1.1 ready, turn it off again. Expected: **Restart now** still installs.
    Turn it on and go back.
12. **Windows shuts down.** Get 0.1.1 ready and restart Windows with Curio open. Expected: Windows restarts without
    waiting for Curio, and nothing is installed. Start Curio: it is still 0.1.0, and says "Curio 0.1.1 is ready."
    without downloading again.
13. **An update that fails.** Get 0.1.1 ready. Press Win+R, type `cmd`, and enter
    `cd /d %LOCALAPPDATA%\CurioApp\current`, which keeps the update from replacing that folder. Leave the black window
    open and press **Restart now**. Expected: after 10 seconds or more, 0.1.0 starts again with your library, and
    **Settings…** → **Updates** says "Curio 0.1.1 could not be installed. You still have 0.1.0." Write down anything the
    update's own window shows. Close the black window and press **Restart now** again. Expected: 0.1.1 installs and
    starts.
14. **Uninstall.** Expected: as in step 15 of part 1.

## Part 3: from 0.1.2 to 0.1.3

1. **The message comes back.** In 0.1.2, with **Get test versions too** ticked: **Check now**, and wait for "Curio 0.1.3 is
   ready." Untick **Get test versions too**, tick it again, wait until it is ready again, and close Settings. Expected: the
   message "Curio 0.1.3 is ready." is there again. Press **Restart now**. Expected: Curio 0.1.3.
2. **Nobody chose.** Close Curio. Press Win+R, enter `%LOCALAPPDATA%\Curio\settings.json`, delete the line with
   `"GetTestVersions"` and save. This makes Curio forget that you ever chose. Start Curio, open **Settings…** → **Updates** and
   click **Check now**. Expected: **Get test versions too** is ticked, and under it stands "You use a test version, so you
   get newer ones until the finished version is out."
3. **A choice stays.** Untick it, then close Curio and start it again. Expected: still unticked, with "They come first and are
   less tested." Tick it again: from now on you get every test version, also after a finished one.
4. **From 0.1.5 on: a second tick stops at the finished version.** Right after the update to 0.1.5, untick the box and tick
   it again, as fast as you like. Expected: under it stands again "You use a test version, so you get newer ones until the finished version is out."

## Results

Report back: "MU part 1 smoke: all pass" (or part 2), or the failing step numbers with a screenshot, plus:

| What | Your answer |
| --- | --- |
| Part 1, step 3: did Windows warn? | |
| Part 1, steps 5–6: the name, and the Details of the setup file | |
| Part 1, step 9: the sentence you got | |
| Part 1, steps 11–13: all refused? | |
| Part 1, step 14: size of `CurioApp` | |
| Part 1, step 15: what was left, what was gone | |
| Part 2, step 1: the warning of Windows | |
| Part 2, step 5: progress window in front, any warning | |
| Part 2, steps 8–12: import, two windows, second start, network, shutdown | |
| Part 2, step 13: the failed update, and what its window showed | |
| Part 3 | |
| Anything slow, confusing or wrong-looking | |
