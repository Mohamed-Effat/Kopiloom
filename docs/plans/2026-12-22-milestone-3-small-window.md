# Milestone 3: the small window

- Date: 2026-12-22
- Status: Done, apart from the manual checks noted in the steps

## Goal

A small, clean window shows every running job as a card with a progress bar, speed and time left, and
an expand button for more detail. It opens when a job starts from the app or Explorer, shows a
"Resuming in 10 s" countdown at logon when jobs were interrupted, and closes by itself when the jobs are
done. "Copy to…" and "Move to…" open it with a destination picker.

The main plan is [2026-12-22-kopiloom-app.md](2026-12-22-kopiloom-app.md); this file details Milestone 3.

## Approach

### Names and launch

- The WinUI app is `Kopiloom.exe`, the main exe. The CLI is renamed `kopi.exe`: Windows file names
  ignore case, so `kopiloom.exe` and `Kopiloom.exe` could not share the install folder.
- `Kopiloom.exe` with no arguments opens the small window for now; the dashboard replaces that in
  Milestone 4.
- `Kopiloom.exe --copy-to <items>` and `--move-to <items>` open the destination picker. Explorer's
  entries (Milestone 5) call these.
- `Kopiloom.exe --resume-at <UTC ticks>` shows the logon countdown.
- **One app process.** `AppInstance.FindOrRegisterForKey` from the Windows App SDK: a second launch hands
  its arguments to the first and exits, so a second "Copy to…" adds a card instead of a second window.
- The app exits when its last window closes. A cold start takes about a second; keeping the process
  alive for faster reopening can come later.

### The window

- About 440 px wide; its height follows the cards. It opens at the bottom right of the work area, by the
  tray, and can be moved. Not resizable or maximizable. Mica on Windows 11, acrylic on Windows 10.
- **Job card:**
  - title: "Copying 1,204 items to Games" (the destination folder's name)
  - pause/resume and cancel buttons; cancel asks first and says files already finished stay
  - progress bar, then "48.2 MB/s · 3 min left"
  - while counting: "Counting files…" with the bar running indeterminate until totals are known
  - waiting for the network: the bar turns paused (amber) and the line reads "Waiting for `\\Neo-PC\...`"
  - queued: "Waiting for the job ahead on the same disk"
  - paused: paused bar and a Resume button
  - finished: "Done · 1,204 files · 2.1 GB", or "Done with 3 errors" with a Retry button
- **Expanded card** (chevron): the files being copied, files done of total, bytes done of total, a speed
  graph of the last minute, skipped and failed counts. Opening the error list in the dashboard arrives
  with Milestone 4.
- **Closing.** When every card is finished, the window closes after 8 seconds unless the pointer is over it.
  It stays open while any job finished with errors, so the user sees them.
- **Logon countdown.** When the agent starts at logon and finds interrupted jobs, it starts
  `Kopiloom.exe --resume-at <time>`. The card reads "Resuming 2 jobs in 10 s" with Resume now and Not now.
  Not now pauses those jobs. The agent still resumes them itself at that time if the app never started,
  so a missing or crashed app cannot leave jobs waiting forever.

### Destination picker ("Copy to…", "Move to…")

- The card lists the items ("3 items from Downloads"), the recent destinations (the last 8, newest first),
  and Browse… (the folder picker).
- Options under an expander: conflict policy, verify after copying.
- Start sends the job to the agent and the card turns into a progress card.
- Recent destinations are kept in `%AppData%\Kopiloom\settings.json`, which the dashboard's settings join
  in Milestone 4.

### Agent changes

- `Watch` for all jobs also returns jobs that finished in the last minute, so a card can show how its job
  ended.
- `Pause` of an interrupted job (not running or queued) marks it paused; "Not now" uses this.
- At logon with interrupted jobs, the agent starts the app with the countdown.

### Icon

A first app icon (`Assets\Kopiloom.ico`): shown by the window, the taskbar and the agent's tray. It can be
redesigned later without code changes.

## Steps

- [x] Rename the CLI to `kopi.exe`
- [x] App entry point with single instance and argument hand-over
- [x] Agent client in the app; job cards with every state; expand panel with the speed graph
- [x] Window sizing, placement, backdrop and auto-close
- [x] Destination picker with recent destinations and options
- [x] Agent: recently finished jobs in `Watch`, pausing interrupted jobs, logon countdown launch
- [x] Icon for the app and the tray (`tools\build\Make-Icon.ps1` draws it)
- [ ] Manual checks below. Checked on this PC at 125% scaling, with window captures: a copy from
  `\\Neo-PC` shown live, details expanded, pause and resume, the done state and auto-close, "Copy to…"
  with a recent destination, a second launch joining the first window, the countdown card. Still for the
  user: Browse… (the folder picker), Cancel with its dialog, and the logon countdown after a real restart.

## Testing

- **Automated:** the agent changes get integration tests (recently finished jobs in snapshots, pausing an
  interrupted job). The window has no automated UI tests in this milestone.
- **By hand:**
  - a large copy from `kopi copy … --detach` while `Kopiloom.exe` is open: the card appears and moves
  - expand, pause, resume, cancel; the done state and auto-close
  - `Kopiloom.exe --copy-to <file> <folder>`: pick a recent destination and a browsed one
  - a second `--copy-to` while the window is open adds a card to the same window
  - Windows 10 (acrylic) on this PC

## Out of scope

- The dashboard, its error list and settings page (Milestone 4).
- Registering Explorer entries (Milestone 5).
