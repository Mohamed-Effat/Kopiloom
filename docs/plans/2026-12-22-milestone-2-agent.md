# Milestone 2: the background agent

- Date: 2026-12-22
- Status: In progress

## Goal

One background process per user, `Kopiloom.Agent.exe`, runs every copy and move. Closing a window or the
CLI does not stop a job. After a restart or a crash, unfinished jobs carry on by themselves once the user
logs on. The PC stays awake while a job runs. A tray icon shows that Kopiloom is working and can pause,
resume or exit.

The main plan is [2026-12-22-kopiloom-app.md](2026-12-22-kopiloom-app.md); this file details Milestone 2.

## Approach

### Talking to the agent (`Kopiloom.Protocol`)

- A named pipe, `\\.\pipe\Kopiloom-<user SID>`, opened with `PipeOptions.CurrentUserOnly` on both ends, so
  only the same Windows user can connect. `KOPILOOM_PIPE` overrides the name for tests.
- Each message is a 4-byte length followed by UTF-8 JSON, serialized with source-generated
  `System.Text.Json` so the NativeAOT builds need no reflection.
- Requests, each answered by one response with the same id:
  - `StartJob` (operation, sources, destination, options): continues an unfinished job with the same
    sources and destination, or creates one. Returns the job id.
  - `ListJobs`, `GetErrors` (failed items of a job).
  - `Pause`, `Resume`, `Cancel`, `Retry` (failed items again, optionally with a new conflict policy).
  - `Watch` (one job or all): the response is followed by a `JobSnapshot` event four times a second
    until the client disconnects.
  - `Shutdown`: pause every job safely and exit.
- `JobSnapshot` carries what the UI and CLI show: state, totals, done, speed, waiting-for root, current
  files, failed count.

### The agent (`Kopiloom.Agent`)

- **One per user.** A named mutex `Local\Kopiloom-agent`; a second copy exits at once.
- **Job manager.** Holds a `JobRunner` per running job. Speed is worked out here from the runner's
  `TransferredBytes`, so every client shows the same number.
- **Queue by disk.** Each job gets a set of disk keys: the physical disk number of each local path
  (`IOCTL_STORAGE_GET_DEVICE_NUMBER` on its volume) and the server name of each network path. A job waits
  while a running job shares a key with it, because the two would only slow each other down. Jobs with no
  key in common run side by side.
- **Starting up.** Jobs left `Active` (running when the agent stopped, crashed or the PC shut down) are
  queued again. `Paused` jobs stay paused; the user paused them. A job paused because the disk was full
  stays paused until the user resumes it.
- **Logon.** `kopiloom autostart on` adds `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\Kopiloom`
  pointing at `Kopiloom.Agent.exe --logon`; `off` removes it. Milestone 6's installer calls the same
  code. With `--logon`, the agent waits 10 seconds before resuming, so the network has time to come up and
  the user can exit from the tray first. The small window's "Resuming in 10 s" with Cancel arrives with
  Milestone 3.
- **Keep awake.** While any job runs, a dedicated thread holds `SetThreadExecutionState(ES_CONTINUOUS |
  ES_SYSTEM_REQUIRED)`; when the last job stops, it releases it. The display may still turn off.
- **Shutdown and sign-out.** A hidden window receives `WM_QUERYENDSESSION` and `WM_ENDSESSION`. The agent
  stops every job, flushes the journal and leaves those jobs marked `Active`, so they resume at the next
  logon. The journal is crash-safe without this; stopping first just means less work is repeated.
- **Tray icon.** `Shell_NotifyIcon` on the same hidden window. The tooltip shows the number of jobs and the
  total speed. The menu: Pause all, Resume all, Exit. Open Kopiloom is added with the app in Milestone 3.
  Exit while jobs run asks first, then pauses them safely.
- **Log.** `%LocalAppData%\Kopiloom\logs\agent-<date>.log`: start, stop, job state changes and errors.
  Files older than 14 days are deleted.

### Cancelling

`Cancel` stops a job, deletes its part files, and marks it `Cancelled`. Files already finished stay at the
destination. For a move, the files already moved stay moved; the CLI and the app say so.

### The CLI becomes a client

- `copy` and `move` send `StartJob` to the agent, starting the agent first if it is not running, then show
  the same progress line by watching the job. Ctrl+C stops watching only: the job keeps running, and the
  CLI prints how to follow, pause or cancel it.
- `--detach` returns as soon as the job is accepted. Explorer's menu entries (Milestone 5) use it.
- New commands: `watch <job>`, `pause <job>`, `cancel <job>`, `autostart on|off`, `agent stop`.
- `--no-agent` runs the job inside the CLI, as in Milestone 1, for benchmarks and debugging.

## Steps

- [x] Protocol messages, framing and source-generated JSON; round-trip tests
- [x] Engine: cancel with part-file clean-up; disk keys for the queue
- [x] Agent: single instance, pipe server, job manager with queue by disk, resume on start
- [x] Agent: keep-awake thread, hidden window with tray icon and shutdown handling, log files
- [x] Autostart on and off
- [x] CLI: client commands, starting the agent, watch, detach, `--no-agent`
- [x] Integration test: a job through a real agent process, the agent killed and restarted mid-job, the
  job finished and the tree identical
- [x] Kill harness: the same, killing the agent at random moments many times (the last item of Milestone 1)
- [ ] Manual checks below (the CLI flow, agent stop and autostart on/off are checked; the tray icon,
  sign-out and network loss need the user)

## Testing

- **Automated.** Protocol round trips. An agent process started with its own `KOPILOOM_JOURNAL` and
  `KOPILOOM_PIPE`, so tests never touch real jobs: start a copy and a move, kill the agent with
  `Process.Kill` part-way, start it again, and check the job resumes by itself and the destination
  matches the source by hash. The kill harness repeats this at random moments.
- **By hand on this PC:**
  - Tray icon appears while the agent runs; Pause all, Resume all and Exit work.
  - Sign out and back in during a copy: the job carries on after logon.
  - **Network loss:** copy a large folder from `\\Neo-PC`, then disable Neo-PC's network adapter (on
    Neo-PC, not this PC) for a minute. The job must show "waiting for `\\Neo-PC\...`" and finish with no
    failed files once the adapter is back on.

## Out of scope

- The small window and the dashboard (Milestones 3 and 4); settings stay at their defaults until then.
- Explorer menu entries (Milestone 5).
- Registering autostart from the installer (Milestone 6).
