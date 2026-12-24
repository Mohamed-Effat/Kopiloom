# Kopiloom: a resumable copy and move app for Windows

- Date: 2026-12-22
- Status: Milestones 0 to 6 built; the first release waits for the owner

## Goal

A Windows app that copies or moves files and folders, with network shares (SMB) as the main use, and
never loses track of where it is. If the network drops, the app waits and carries on. If the app is closed, the
machine sleeps, or it shuts down or loses power, the job continues from where it stopped the next time
the user logs on. Moving never deletes a source file until its copy is safely on the destination disk.

The user starts jobs from Explorer's right-click menu or from the app. They watch them in a small window
with a progress bar, or in a large dashboard with every detail. The app installs from one Setup.exe and
updates itself from GitHub Releases, the same way Co-op Warrior does.

`prototype\Copy-Resumable.ps1` is the robocopy script this grows out of. Its two real runs are the
benchmarks in [Performance targets](#performance-targets).

## Decisions

### Technology

| Part | Technology | Why |
|---|---|---|
| Copy engine | C# on .NET 10, calling Win32 directly (`LibraryImport`) | Copy speed is limited by the disks and the network, not the language. Direct Win32 calls give unbuffered and overlapped I/O, and pooled aligned buffers keep the hot path free of allocations. |
| Background agent and `kopi.exe` CLI | .NET 10 compiled with NativeAOT | Starts in tens of milliseconds and uses little memory. Explorer starts the CLI on every right-click action. |
| Journal | SQLite (`Microsoft.Data.Sqlite`) in WAL mode | Crash-safe transactions without writing our own log format. Batched commits easily keep up with hundreds of thousands of files. |
| UI | WinUI 3, unpackaged and self-contained, same setup as Co-op Warrior | Modern Fluent look (Mica, light and dark) and a stack that is already known to work. It runs in its own process, so a busy window can never slow a copy. |
| Installer and updates | Velopack 1.2.x with `GithubSource`, same as Co-op Warrior | One per-user Setup.exe with no admin prompt, and small delta updates. |
| Optional Explorer handler (later) | C++ `IExplorerCommand` DLL | Explorer loads it in-process, so it should not carry a .NET runtime. |

**The updater does not limit the choice of technology.** Velopack has SDKs for C#, Rust and C++, so it
fits whatever the engine is written in. Rust was considered for the engine. It would add a second
language and a foreign-function layer without measurably speeding up work that waits on I/O.

**.NET 10 rather than 9.** .NET 10 is the long-term-support release, supported until November 2028.
.NET 9 support has ended. The dev PC has both SDKs (10.0.405 and 9.0.305).

### Processes

```
Explorer right-click ──► kopi.exe (CLI, NativeAOT) ──┐
                                                      │  named pipe (\\.\pipe\Kopiloom-<user SID>)
Kopiloom.App (WinUI 3: small window, dashboard) ◄────────┤
                                                      ▼
                     Kopiloom.Agent (NativeAOT): runs every job, owns the journal, shows the tray icon
```

- **The agent does all the copying.** It runs per user, starts at logon (`HKCU\...\Run`), and keeps
  running when every window is closed. Only one agent runs per user, enforced by a named mutex.
- **It is a per-user process, not a Windows service.** A service runs as a different account. It cannot
  see the user's mapped drives or the credentials they saved for `\\Neo-PC`, and it would need admin to
  install.
- **The UI is a client.** Closing or crashing it does not affect a running job. It starts on demand and
  exits a few minutes after its last window closes.
- **`kopi.exe` passes the request to the agent and exits.** If the agent is not running, the CLI starts it.

### Data locations

- Program: `%LocalAppData%\Kopiloom\current` (Velopack replaces this folder on every update).
- Journal, settings and logs: `%AppData%\Kopiloom`. Never the program folder.

## Correctness

Correctness rests on one rule. **The journal records a step only after the step is durable on disk, and
the step that follows it never starts before that record is written.** Every crash then leaves a state
the next start can recognize and finish.

### What a job is

A job is a list of sources, a destination folder, an operation (Copy or Move) and options (conflict
policy, verification, threads). The journal holds the job and one row per file and directory. A file row
holds the relative path, the size and last-write time recorded at scan time, its state, the number of
bytes written durably, the attempt count and the last error.

### File states

```
Pending ─► Copying(durable offset) ─► Placed ─► Verified ─► SourceDeleted ─► Done
                │                       │          (optional)    (Move only)
                └──► Failed / Skipped ◄─┘
```

### How one file is copied

1. Write to a `<name>.kopiloom-part` file in the destination folder. A half-copied file never sits
   under its real name. That is the problem the prototype left in `AoE3DE\Game\Art` when it was stopped.
2. For files at or above the large-file threshold (16 MB to start with), every 64 MB or 5 seconds, call
   `FlushFileBuffers` on the destination, then record the durable offset in the journal.
3. When the data is complete, flush, then set the timestamps and attributes.
4. Rename the part file to its real name with `MoveFileEx(MOVEFILE_WRITE_THROUGH)`, replacing an existing
   file only if the conflict policy allows it. Then record `Placed`.
5. Check that the source's size and last-write time still match the values recorded when its copy
   started. If they don't, the source changed during the copy and the file is copied again. This happened
   to four files in the ContraX run.
6. If verification is on, hash both sides (XXH3) and compare them, then record `Verified`.
7. **Move only:** delete the source file, then record `SourceDeleted`. When every child of a source
   directory is done, the directory is removed, deepest first, and only if it is empty.

### Recovery after a crash, kill or power loss

| Journal says | What is on disk | What happens on resume |
|---|---|---|
| Copying at offset N | Part file at least N bytes long, source unchanged | Truncate the part file to N and continue from N |
| Copying at offset N | Source size or time changed | Start this file again |
| Copying | Part file missing | Start this file again |
| Copying | Real file present, part file gone (crashed between rename and record) | Compare size and time with the source. If they match, record `Placed`. If not, copy again. |
| Placed | Source present | Continue from step 5 |
| Placed or Verified (Move) | Source already gone, destination present | Record `SourceDeleted` |
| Any state before Placed | Source and destination both missing | `Failed: source no longer exists` |

### Moving within one volume

When the source and the destination are on the same volume, a move is a rename: `MoveFileEx` on each
top-level item, which is instant and atomic. The journal records the intent before the rename and the
result after it. On resume, the app checks which path exists.

### Interruptions

- **Network loss.** These errors mean the source or destination is out of reach, not that a file is bad:
  53 `BAD_NETPATH`, 55 `DEV_NOT_EXIST`, 59 `UNEXP_NET_ERR`, 64 `NETNAME_DELETED`, 121 `SEM_TIMEOUT` and
  1231 `NETWORK_UNREACHABLE`. On these the job switches to "Waiting for `\\Neo-PC`", probes it with
  backoff (1 s rising to 30 s), and carries on when it answers. Waiting does not use up retry attempts.
- **Other file errors** (access denied, file in use, path too long) are retried with a delay, 3 times by
  default. After that, the file goes on the job's error list with Retry and Skip, and the job carries on
  with the next file.
- **Disk full** pauses the whole job and tells the user how much space is still needed.
- **App closed or agent killed.** The journal is already up to date, so nothing is lost.
- **Sleep.** While a job runs, `SetThreadExecutionState` keeps the machine awake. This is a setting, on by
  default. After resuming from sleep the network usually needs a few seconds, which the waiting state
  covers.
- **Shutdown, restart, power loss.** At logon the agent starts and finds unfinished jobs. By default it
  shows the small window with "Resuming in 10 s" and a Cancel button. A setting can change this to always
  ask or to resume silently.
- **Update while a job runs.** The update waits until no job is running, or the user picks "Pause jobs
  and update". The journal makes the pause safe, and jobs resume after the restart.

### Conflicts

When the destination already has a file with the same name, the default is to skip it if the size and
time match, and otherwise ask. The answer can apply to the rest of the job. The other policies are
overwrite, overwrite if older, keep both (the new one becomes `name (2).ext`), and skip.

## Performance

- **Large files** (16 MB and above) use a custom pipeline. The destination is opened with
  `FILE_FLAG_NO_BUFFERING` and preallocated to the final size. Several reads of 4 MB aligned buffers are
  kept in flight, overlapped with writes. Because these files are copied by the app's own code, it knows
  exactly how many bytes are durable, so they resume from an offset.
- **Small files** use `File.Copy` (Windows `CopyFileEx`) into the part file, which copies the data, the
  attributes and the last-write time. Restarting a small file after a crash costs almost nothing, so it
  needs no offset.
- **Same server (later).** When the source and the destination are on the same SMB server, `CopyFile2`
  would let the server copy the data itself (copy offload) without sending it through this PC.
- **Parallel workers.** The default is 8 when a source is a network share and 4 otherwise. The count can be
  changed per job. Using 1 when the source and the destination are the same spinning disk, detected with
  `IOCTL_STORAGE_QUERY_PROPERTY` (seek penalty), is not built yet.
- **Folders are listed while copying starts.** The scan uses .NET's directory enumeration, which returns
  each entry's size, times and attributes from the listing, so no file is opened during the scan. Copying
  starts with the first files found, and the full total, which the ETA needs, arrives as the scan finishes.
- **Journal writes are batched**, one transaction about every 250 ms. Progress goes to the UI at most four
  times a second.
- **Live progress counts bytes as they are written**, not when a file finishes. The prototype's bar sat at
  0% during a 38 GB folder of large files.

### Performance targets

The finished engine must at least match robocopy on the two real runs:

| Data | Robocopy `/MT:16` result | Target |
|---|---|---|
| ContraXRemastered-Master: 255,441 files, 149 GB, mostly small | 1 h 29 min (about 28 MB/s) | Same time or less |
| SteamLibrary: 6,608 files, 237 GB, mostly over 1 GB | About 50 MB/s measured on the network | Same rate or faster |

The Steam libraries are off limits for tests and benchmarks, so the large-file target is checked with
other large files on Neo-PC.

**Results so far** (Milestone 1, 8 workers each, from `\\Neo-PC` to this PC's SSD with nothing else on the
network; the tools took turns, so each had the same cache advantage):

| Data | Robocopy (1st / 3rd run) | Kopiloom (2nd / 4th run) |
|---|---|---|
| `ContraXRemastered-Master\rea`: 5,502 small files, 0.27 GB | 25.0 / 27.4 MB/s | 26.1 / 25.0 MB/s |
| `ContraXRemastered-Master\ContraX-Source`: 3 files, 2.37 GB | 28.2 / 29.0 MB/s | 41.2 / 43.7 MB/s |

Every copy matched the source in file count and bytes. Small files are level with robocopy; large files
are about 50% faster.

## User interface

### Small window (opens for every new job)

About 420 × 140 px, Mica background, one card per running job, up to three visible before it scrolls.

```
┌───────────────────────────────────────────────┐
│ Copying 1,204 items to D:\Games            ⏸ ✕│
│ ████████████████░░░░░░░░░░  61%                │
│ 48.2 MB/s · 3 min left                      ⌄ │
└───────────────────────────────────────────────┘
```

The chevron (⌄) expands the card with:

- the current file
- files done of the total
- bytes done of the total
- a speed graph for the last minute
- the number of errors, with a link to them
- an "Open dashboard" link

When a job is waiting for the network, its bar turns amber and reads "Waiting for `\\Neo-PC`". When the
last job finishes, the window shows a summary for a few seconds and then closes. A setting can keep it open.

### Dashboard

- **Jobs:** active, queued and history, with operation, sources, destination, progress, speed, ETA, state
  and start time. Selecting a job shows its details.
- **Job details:**
  - the overall bar
  - per-folder bars, like the prototype's PROGRESS.md table
  - a live speed chart
  - a file list that filters by state (failed, skipped, changed during copy, waiting)
  - the error list with Retry, Skip and Retry all
  - Pause, Resume and Cancel. Cancelling a Move leaves the files already moved at the destination and
    tells the user so.
  - export a report as Markdown
- **New job:**
  - add sources by drag and drop or with Add files and Add folder
  - a destination with recent destinations
  - Copy or Move
  - options: conflict policy, verify, number of workers, keep timestamps
  - Start now, or Add to queue
- **Queue:** jobs that share a physical disk run one after another by default, because they would only
  slow each other down. Jobs on separate disks run side by side.
- **Settings:**
  - what happens at logon with unfinished jobs
  - keep the machine awake
  - default workers and verification
  - **Explorer menu entries:** one switch that shows or hides all of them, and a switch per entry.
    The user can change them at any time; a change adds or removes the registry entries at once, with no
    restart of Explorer or the app.
  - check for updates automatically
  - theme
- **About:** version, Check for updates, Update and restart, as on Co-op Warrior's About page.

### Tray icon

Owned by the agent: an icon that shows when a job is running, Open dashboard, Pause all, Resume all, Exit.
Exit asks for confirmation while jobs are running, then pauses them safely.

## Explorer integration

The dev PC runs Windows 10, so the classic right-click menu comes first. On Windows 11 these entries
appear under "Show more options".

- Registered per user under `HKCU\Software\Classes` (`*\shell`, `Directory\shell`,
  `Directory\Background\shell`), so no admin is needed. Velopack's install hook adds the entries the
  settings allow (all of them on a new install) and its uninstall hook removes them all.
- **Shown or hidden from the app.** The dashboard's settings page has a switch for all the entries and one
  per entry, so the user can hide them and bring them back at any time. Turning a switch off deletes that
  entry's registry key; turning it on writes it again. The choice is kept in the settings file, so an
  update re-registers only the entries the user left on.
- **The commands run `Kopiloom.Agent.exe --shell …`**, a windowed program, so no console flashes up.
- Entries on files and folders:
  - **Kopiloom: Copy to…** and **Kopiloom: Move to…** open the small window with a destination picker and the
    recent destinations.
  - **Kopiloom: Copy** and **Kopiloom: Cut** remember the selection for a later paste.
- Entry on a folder or its background: **Kopiloom: Paste here**, which starts the job.
- **Selecting many items.** For a classic menu entry, Explorer starts the command once per selected item.
  Each process sends its item to the agent, and the agent gathers the items that arrive within about
  400 ms into one destination picker or one selection.
- **Later:** a C++ `IExplorerCommand` handler receives the whole selection in one call. On Windows 11,
  together with a sparse package, it puts the entries in the top-level menu. The sparse package must be
  signed, which needs a code-signing certificate.

## CLI

`kopi.exe` is what Explorer calls, and it is also useful for scripts and tests:

```
kopi copy <source>... <destination> [--verify] [--workers N] [--conflict skip|overwrite|older|keep-both] [--wait]
kopi move <source>... <destination> [...]
kopi jobs                      # list jobs and their state
kopi pause|resume|cancel <id>
```

## Installer, updates and releases

The same setup as Co-op Warrior. Its files to copy and adapt:

- `src\Core\Updater.cs`
- `src\Program.cs`
- `tools\release\Release.ps1`
- `.github\workflows\release.yml`
- `docs\releasing.md`
- the About page

The release details:

- `vpk pack` produces `Kopiloom-win-Setup.exe`, a portable zip, and full and delta packages.
- `Kopiloom.App` is the main exe. Its `Program.Main` calls `VelopackApp.Build().Run()` before WinUI starts,
  and it carries the install, update and uninstall hooks. The hooks register and remove the Explorer
  entries and the logon entry, and stop the agent before an update or an uninstall.
- All three executables ship in the one package. Velopack replaces them together.
- **The GitHub repo goes public when the build is finished, before the first release.** `GithubSource`
  reads releases without a token only from a public repo. Until then it stays private.
- Releases are built and published by the Release workflow on GitHub's runner, never from the dev PC, and
  only when the owner asks.

## Repository layout

```
src\Kopiloom.Core\       engine: scan, copy pipeline, journal, Win32 interop. No UI, no pipe.
src\Kopiloom.Protocol\   pipe messages, shared by agent, CLI and UI (source-generated JSON, AOT-safe)
src\Kopiloom.Agent\      NativeAOT host: job scheduler, pipe server, tray icon, logon resume
src\Kopiloom.Cli\        NativeAOT kopi.exe
src\Kopiloom.App\        WinUI 3: small window, dashboard, settings, Velopack entry point
tests\Kopiloom.Core.Tests\   unit tests and fault-injection tests
tests\Kopiloom.Bench\        benchmark harness against robocopy
tools\release\        Release.ps1
prototype\            the robocopy script this started from
docs\                 plans, decisions, architecture, releasing
```

## Steps

### Milestone 0: repo and groundwork

- [x] Local git repo with the personal identity, and a private GitHub repo
- [x] Install the .NET 10 SDK
- [x] Solution and empty projects, `Directory.Build.props` (nullable, warnings as errors, AOT analyzers on
  for Core, Protocol, Agent and Cli)
- [x] Benchmark harness that times robocopy and Kopiloom on the same tree

### Milestone 1: the engine, headless

- [x] Win32 interop: long paths, reparse points not followed, unbuffered and overlapped I/O
- [x] Journal schema and batched writer
- [x] Scanner that lists folders and streams rows into the journal
- [x] Copy pipeline for large files and the `File.Copy` path for small files, both writing part files
- [x] File state machine, resume rules from the recovery table, source-changed check
- [x] Move: across volumes (copy, then delete) and within a volume (rename)
- [x] Network-wait state with probing, retry policy, error list
- [x] Fault-injection tests for every row of the recovery table
- [x] `kopi copy`/`kopi move` working in-process (before the agent exists), to replace the prototype
- [x] First real test from `\\Neo-PC`, with robocopy for comparison
- [x] Automated process-kill harness: 100 kills of the agent mid-job, for a copy and a move, lost nothing

### Milestone 2: the agent

Detailed in [2026-12-22-milestone-2-agent.md](2026-12-22-milestone-2-agent.md).

- [x] Agent host with single-instance mutex, pipe server and protocol
- [x] Job scheduler: queue by physical disk, pause, resume, cancel
- [x] Logon start and resume prompt, keep-awake, safe exit
- [x] Tray icon
- [x] CLI talks to the agent and starts it when needed

### Milestone 3: small window

Detailed in [2026-12-22-milestone-3-small-window.md](2026-12-22-milestone-3-small-window.md).

- [x] WinUI 3 app shell, pipe client, live job snapshots
- [x] Job cards with progress, speed, ETA, expand panel, pause and cancel
- [x] Network-waiting and finished states, destination picker for "Copy to…" and "Move to…"

### Milestone 4: dashboard

Detailed in [2026-12-22-milestone-4-dashboard.md](2026-12-22-milestone-4-dashboard.md).

- [x] Job list and history
- [x] Job details: per-folder bars, speed chart, file list with filters, error list actions, Markdown report
- [x] New job page, queue view, settings

### Milestone 5: Explorer menu

Detailed in [2026-12-22-milestone-5-explorer-menu.md](2026-12-22-milestone-5-explorer-menu.md).

- [x] Registry entries for Copy to, Move to, Copy, Cut and Paste here
- [x] Grouping a multi-item selection into one job
- [x] Settings page switches (all entries, and each entry) that add and remove them at once, kept across updates

### Milestone 6: installer and updates

Detailed in [2026-12-22-milestone-6-installer.md](2026-12-22-milestone-6-installer.md).

- [x] Velopack entry point and hooks (Explorer entries the settings allow, logon entry, stop agent)
- [x] Updater and the About page; pausing jobs for an update and resuming them after it
- [x] Release.ps1, release workflow, releasing.md
- [x] When the build is finished: make the repo public, then the first release (0.2.0, 2026-12-24; see
  [2026-12-24-icon-readme-release.md](2026-12-24-icon-readme-release.md))

### Later

- [ ] C++ `IExplorerCommand` handler; Windows 11 top-level entries (needs a code-signing certificate)
- [ ] Verification pass after a job, like the robocopy `/L` compare that caught the four changed files
- [ ] Bandwidth limit
- [ ] One worker when the source and the destination are the same spinning disk
- [ ] Copy offload with `CopyFile2` when the source and the destination are on the same SMB server

## Testing

**The first real test is a copy from `\\Neo-PC` to this PC**, as soon as Milestone 1 can copy headless.
`D:\Games\SteamLibrary` on this PC is a live Steam library and is never a test destination.

- **Fault injection (automated).** The engine calls a test hook (`ICrashPoints`) at each step. A test makes
  it throw at a chosen point, which stops the run at once and drops journal records not yet committed, as
  a crash would. Each row of the recovery table has a test that crashes at that point, resumes, and checks
  that the destination matches the source and that a Move left no source file and lost no data.
- **Process kill (automated).** A harness starts real copy and move jobs on a generated tree of mixed file
  sizes. It kills the agent at random moments, a hundred times per run, then resumes each time and compares
  both trees by hash.
- **Power loss (by hand).** Hard-reset a Hyper-V VM mid-job, a few times, and check the tree afterwards.
  A process kill does not show what reached the disk, so only a real reset tests the flush order.
- **Network loss (by hand).** Copy from `\\Neo-PC`, then disable the network adapter for a minute. The job
  must show "Waiting" and carry on by itself, with no failed files.
- **Benchmarks.** The two targets above, on the real data, compared with robocopy.

## Out of scope

- Replacing Explorer's own Ctrl+C and Ctrl+V or drag-and-drop copying.
- Syncing or mirroring (deleting destination files that are not in the source).
- Copying NTFS permissions (ACLs) and file owners. Timestamps and attributes are copied.
- macOS and Linux.

## Open questions

- **Code-signing certificate.** Without one, Windows SmartScreen warns about Setup.exe for an unknown
  publisher, as it does for Co-op Warrior, and the Windows 11 top-level menu is not possible.
