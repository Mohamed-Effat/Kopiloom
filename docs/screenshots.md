# README screenshots

The README shows four screenshots of the real app, in `docs/images/`:

| File | What it shows |
|---|---|
| `dashboard.png` | The dashboard: a copy in progress, selected, and two finished jobs |
| `small-window.png` | The small window with a running job and the details panel open |
| `file-already-there.png` | The small window asking about a file that is already at the destination |
| `copy-to.png` | The Copy to window, with two recent destinations and one chosen |

`download.svg` is the README's download button. It links to
`releases/latest/download/Kopiloom-Setup.exe`, so it always gets the newest release.

The repo is public, so **no screenshot may show a user name, PC name, email address or real path.** The steps below
avoid that by running the app against demo folders. Check every image before committing it anyway.

## Taking them again

1. **Build a separate copy** so the owner's installed Kopiloom is not touched:
   `tools\build\Publish-Dev.ps1 -Output <folder outside the repo>`.
2. **Point it at its own pipe, journal and settings** in every shell that runs it:
   ```powershell
   $env:KOPILOOM_PIPE = 'kopiloom-demo'
   $env:KOPILOOM_JOURNAL = '<demo folder>\journal.db'
   $env:KOPILOOM_SETTINGS = '<demo folder>\settings.json'
   ```
   In the settings file, turn off what would get in the way or touch the system:
   ```json
   { "checkForUpdates": false, "closeWhenDone": false, "desktopShortcut": false,
     "startMenuShortcut": false, "explorerMenu": false,
     "recentDestinations": ["D:\\Kopiloom demo\\USB drive", "D:\\Kopiloom demo\\Backup"] }
   ```
   The app reads the settings when it starts, so restart it after changing them.
3. **Make demo data in a neutral folder**, such as `D:\Kopiloom demo`, never under `C:\Users\<name>`, because job
   titles and details show full paths. Create the files with `FileStream.SetLength`: it is instant and the files
   read as zeros. The last set used albums of 40 photos named `IMG_####.jpg` (2 to 8 MB each), six videos of
   3 to 6 GB, and a few project folders.
4. **Make jobs with `kopi.exe`** (`copy <sources> <destination> --detach`). A local SSD copies at 1 to 3 GB/s, so a
   job that stays running long enough to capture needs about 26 GB and `--workers 1`, which gives about 15 seconds.
   For the question about a file that is already there, change a few files at the destination (make them a bit
   bigger and older), then copy the same folder again.
5. **Drive the windows with UI Automation** (`System.Windows.Automation` in PowerShell), not the mouse:
   - Dashboard jobs are list items named like `Copy Videos to D:\Kopiloom demo\USB drive. 34% …`; select one with
     `SelectionItemPattern`. Give each running job a destination no earlier job used, so the name matches only it.
   - In the small window, `ExpandButton` opens the details and `CloseButton` dismisses a finished card.
   - Open the small window on a job with `Kopiloom.exe --show <job id>`, and the Copy to window with
     `Kopiloom.exe --copy-to "<folder>"`. Quote a path with spaces, or it arrives as two items.
   - Select the job and open the details as soon as the job starts: the speed charts only draw from the moment
     they are shown.
6. **Capture each window**, not the screen, with a per-monitor DPI aware tool that uses `PrintWindow` with
   `PW_RENDERFULLCONTENT` and crops to the DWM frame bounds (no shadow). On the dev PC that is
   `%USERPROFILE%\.claude\tools\image\Capture-Window.ps1` (`-List` shows each window's handle; the dashboard and the
   small window share the title "Kopiloom", so pick by `-Handle`). The screen must be unlocked, or every capture
   is black.
7. **Clean up**: stop the demo app and `kopi agent stop` (with the same environment variables), then delete the
   demo folder. Claude Code's safety rules block deleting a folder at the top of a drive, so the owner deletes it.
