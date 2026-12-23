# Feedback round 1

- Date: 2026-12-23
- Status: Done, apart from the checks the owner runs
- Main plan: [2026-12-22-kopiloom-app.md](2026-12-22-kopiloom-app.md)

The owner tested 0.1.0 and asked for the changes below.

## Changes

- **Ask me for each file.** A new conflict choice, and the default, as in Windows' own copy. The engine sets a
  conflicting file aside and keeps copying the others; the job then waits for the answer. The small window and the
  job details show the file, both sizes and dates, Replace, Skip and Keep both, and "Do the same for the other files".
  Answering for all files becomes the job's policy, so a resumed job does not ask again. The agent opens the small
  window when a job started from Explorer or the command line first has a question. `kopi resolve` answers from the
  command line. The old default, "Leave it and list the file as failed", is still offered (`--conflict fail`).
  - Stored values: the engine's `ConflictPolicy.LeaveFailed` keeps 0 and `Prompt` is 5. In the protocol and the
    settings, `Ask` now means "ask for each file" and `LeaveFailed` is new, so a settings file that says `ask`
    gets the new behaviour.
- **Verify** has a line under it saying why someone would turn it on, in the small window and in New job.
- **Failed files** in the job details: a red icon and "Failed: <reason>" in red, up to three lines, with the full text
  as a tooltip.
- **Remove dialog:** "Only the record of the jobs will be removed; files are not touched", with a red Remove button,
  also for removing a single job.
- **New job:** the recent destinations list from the Copy to window; Add folders picks several folders at once (the
  Windows folder dialog with multiple selection, through COM).
- **Installer** with options: `Kopiloom-Setup.exe` (`src\Kopiloom.Setup`) asks for the folder, the shortcuts, starting
  at sign-in and the Explorer menu entries, and takes the same choices on the command line. See docs/releasing.md.
  Settings gained switches for the two shortcuts.
- **Tray menu** lists unfinished jobs, counting ones included; choosing one opens the small window on it.
- **Pause while counting.** A worker took files from its queue without looking at the pause until the queue was
  empty, and while a large folder is counted it rarely is; the job "paused" only after copying every file found so
  far, at 100%. Each worker now checks before every file. A paused job that had not finished counting says so instead
  of "Paused at 100%".
- **Job details refresh.** The folder list was rebuilt every 2 seconds, so its bars started over and the list jumped
  to the top. Rows are now updated in place, and the details refresh only while the job is copying (not while it is
  queued, paused or waiting for the network).
- **Code signing:** `Release.ps1` signs when the `KOPILOOM_SIGN_PARAMS` secret is set; docs/releasing.md lists what
  the owner needs to get a certificate.

## Checks done

- Engine and agent tests, including new ones for pausing with thousands of files queued (it fails without the fix:
  all 2,000 files were copied after the pause), for conflicts set aside and answered one by one and for all, and for
  an answer sent through the agent.
- The pause bug reproduced on a real copy from `\\Neo-PC` before the fix.
- Through a test agent and the published app: the conflict question in the small window, Keep both and then Replace
  for all; failed files and their reasons in the job details; the remove dialog; New job's Add folders dialog.
- The installer window, in its update mode, against the installed copy (without installing).
- Velopack's setup behaviour, with a throwaway package under another name, installed and uninstalled in a scratch
  folder: a silent install does not start the app, `--installto` works, and a second setup without it installs a
  second copy in the default folder.
