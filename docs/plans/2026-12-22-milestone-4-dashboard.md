# Milestone 4: the dashboard

- Date: 2026-12-22
- Status: Done, apart from the manual checks the owner runs
- Main plan: [2026-12-22-kopiloom-app.md](2026-12-22-kopiloom-app.md)

## Goal

The large window. It lists every job (running, queued and finished), shows one job in full detail, starts
new jobs, and holds the settings, including the switches that show and hide the Explorer menu entries.

## Windows and how they open

- `Kopiloom.exe` with no arguments opens the dashboard. This is what the Start menu shortcut runs.
- `Kopiloom.exe --show` opens the small window. `--copy-to`, `--move-to` and `--resume-at` also open the
  small window, as before.
- The small window gets an "Open dashboard" button in its title bar. The tray menu gets "Open Kopiloom",
  and double-clicking the tray icon opens the dashboard.
- Both windows can be open at once in the one app process. The process exits when its last window closes.

## Dashboard pages

A `NavigationView` on the left with four pages.

### Jobs

- A list on the left in three groups: **Running and queued**, **Paused and interrupted**, and **History**.
  Each row shows the operation and what is copied, the destination, a thin progress bar, and a status line.
- Queued rows say what they wait for: "Waits for job 12 (same disk)" or "Waits for the jobs ahead".
- History rows can be removed from the list (one, or Clear finished). Removing a job deletes its journal
  rows, never any file.
- Selecting a row shows its details on the right.

### Job details

- Header: title, status, Pause/Resume, Cancel, Retry failed, Open destination folder, Export report.
- Overall bar with files, size, speed and time left, and a speed chart of the last 5 minutes while it runs.
- **Folders:** one row per top-level folder of each source, with its own bar, like the prototype's
  PROGRESS.md table. Files that sit directly in a source are one row, "Files in <source>".
- **Files:** a list filtered by state (All, Failed, Skipped, Changed during copy, Not done yet, Done), with a
  search box. The list pages through the journal 500 rows at a time, so a job of 255,000 files stays fast.
- **Failed files:** select rows and Retry or Skip them, or Retry all with a chosen conflict policy.
  Retry and Skip are possible when the job is not running.
- **Export report** writes a Markdown file: the job's summary, the folder table and every failed file with
  its error.

### New job

- Sources: drag files and folders onto the page, or Add files and Add folder. Remove selected.
- Destination: a text box with Browse and the recent destinations.
- Copy or Move; conflict policy; verify; workers (Auto, or 1 to 64).
- **Start now** runs the job as soon as its disks are free. **Add to queue** runs it after every job that
  is running or queued when it is added. Adding to the queue lasts until the agent stops; an interrupted
  queued job resumes like any other.

### Settings

Kept in `%AppData%\Kopiloom\settings.json`. The agent rereads the file when the app saves it.

- **After a restart, unfinished jobs:** resume after a 10-second countdown (default), resume without
  asking, or wait for me (they stay paused until resumed).
- **Start Kopiloom when I sign in:** the logon entry that makes resuming after a restart possible.
- **Keep the PC awake while jobs run.**
- **New jobs:** default workers (Auto or a number), verify copies by default, default conflict policy.
- **Small window:** close by itself after jobs finish.
- **Explorer menu:** one switch for all the entries and one per entry. Built in Milestone 5.
- **Theme:** use Windows setting, light, or dark.
- **Updates:** check automatically. Built in Milestone 6, on the About page.

## Protocol additions

- `GetJobDetailsRequest` returns the job's options, times and folder table.
- `ListItemsRequest(jobId, filter, search, offset, limit)` returns one page of files and the total count.
- `RetryRequest` gains optional item ids; `SkipRequest(jobId, itemIds?)` marks failed items skipped.
  Both set the job running again so the engine finishes it, which removes source folders a move left
  behind.
- `RemoveJobsRequest(jobIds)` deletes finished jobs from the journal.
- `ReloadSettingsRequest` makes the agent read the settings file again.
- `StartJobRequest` gains `AfterOthers` for Add to queue.
- `JobInfo` gains file and byte counts; `JobSnapshot` gains `QueuedBehind`.

## Performance

- The dashboard's queries (job totals, the folder table, pages of files) run on a second, read-only SQLite
  connection. In WAL mode, readers never block the journal writer, so opening a large job in the
  dashboard cannot slow a copy.
- Job totals for the list come from one `GROUP BY` over the items table, about 50 ms for 255,000 rows, and
  the agent caches them for finished jobs.
- The dashboard asks for details every 2 seconds while a running job is selected, and not at all for a
  finished one.

## Steps

- [x] Engine: read-only query connection, job totals, folder table, item pages, skip and retry by id, remove job
- [x] Protocol messages and agent handlers; settings model shared by the app and agent; agent rereads it
- [x] Agent: Add to queue, queued-behind in snapshots, logon behaviour and keep-awake from the settings
- [x] App: window routing (`--show`, dashboard by default), Open dashboard in the small window and tray
- [x] Jobs page and job details (folders, files with filters, failed-file actions, speed chart, report)
- [x] New job page with drag and drop
- [x] Settings page
- [x] Tests for the new engine queries and agent requests

## Found and fixed on the way

Two engine bugs in the same crash window of a move, which the 100-kill run hit once and a new engine test
reproduces every time. A move deletes each emptied source folder and then records it. A kill between the two
left the next run (1) trying to delete the folder again and marking it failed, and (2), when the deleted
folder was the source itself, waiting for it forever as if the network were down. The engine now treats a
folder that is gone, while the folder holding the source can be reached, as removed; treats such a source as
finished; and makes every earlier record durable before it starts removing folders.
