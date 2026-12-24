# Kopiloom

Resumable copy and move for Windows, with network shares (SMB) as the main use. The design and the
milestones are in docs/plans/2026-12-22-kopiloom-app.md; read it before changing the engine.

## Build

- `dotnet build Kopiloom.slnx -c Release` builds everything. `global.json` pins the .NET 10 SDK; the
  .NET 9 SDK is also installed on the dev PC.
- **NativeAOT publish** (`Kopiloom.Agent`, `Kopiloom.Cli`) needs the MSVC linker from Visual Studio 2022.
  On the dev PC, `vswhere.exe` is not on PATH, and the publish fails with "'vswhere.exe' is not recognized".
  Put it on PATH for the command first:
  `$env:Path = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer;$env:Path"`
- `dotnet test tests\Kopiloom.Core.Tests -c Release --blame-hang-timeout 60s` runs the engine tests, including
  one crash-and-resume test per row of the plan's recovery table. Keep the hang timeout: an engine bug
  usually shows up as a job that never finishes.
- `dotnet test tests\Kopiloom.Agent.Tests -c Release --blame-hang-timeout 120s` starts real agent processes,
  each with its own `KOPILOOM_PIPE` and `KOPILOOM_JOURNAL`, and includes the kill harness. Set
  `KOPILOOM_KILLS=100` for the long run (about 3 minutes).
- `tools\build\Publish-Dev.ps1` publishes `kopi.exe`, `Kopiloom.Agent.exe` and `Kopiloom.exe` into `dist\`
  (or `-Output <folder>`), where each finds the others. For manual tests, set `KOPILOOM_PIPE`,
  `KOPILOOM_JOURNAL` and `KOPILOOM_SETTINGS` so they do not touch the user's real agent, jobs and settings; a
  process the app or CLI starts inherits them. The user may have an agent running from `dist\`, which locks
  it: publish to another folder rather than stopping it.
- `tools\release\Release.ps1 -Version X.Y.Z` builds `releases\Kopiloom-win-Setup.exe` with Velopack (`vpk`
  1.2.161). Publishing a release happens only in the GitHub workflow, only when the owner asks. See
  docs/releasing.md. 0.2.0 (tag `v0.2.0`) is the first published release; each new one needs a higher version and
  its notes in `docs/release-notes/<version>.md`.
- `kopi.exe` keeps its journal in `%AppData%\Kopiloom\journal.db`. Set `KOPILOOM_JOURNAL` to another
  path for manual tests so they do not mix with real jobs.
- `tests\Kopiloom.Bench` (`kopiloom-bench.exe`) times robocopy or Kopiloom on one tree and checks the copy.
  It writes each run into a new folder under `--dest` and appends to `bench-results.csv`; it never deletes.

## Layout

- `src\Kopiloom.Core` - engine (scan, copy, journal, Win32 interop). No UI and no pipe.
- `src\Kopiloom.Protocol` - pipe messages shared by the agent, CLI and app.
- `src\Kopiloom.Agent` - NativeAOT background process that runs every job: pipe server, queue by disk,
  keep-awake, tray icon, logs in `%LocalAppData%\Kopiloom\logs`.
- `src\Kopiloom.Cli` - NativeAOT `kopi.exe`, the command line. It cannot be called `kopiloom.exe`: Windows
  file names ignore case, and the app is `Kopiloom.exe` in the same folder.
- `src\Kopiloom.App` - WinUI 3 app (`Kopiloom.exe`), the main exe for Velopack. With no arguments it opens
  `DashboardWindow` (pages in `Pages\`, job details in `Controls\JobDetailsView`); `--show`, `--copy-to`,
  `--move-to` and `--resume-at` open `MiniWindow`. `Program.Main` runs Velopack's hooks (`InstallHooks`), then
  hands a second launch to the first instance (`AppInstance`), so every request reaches one process.
- Explorer's menu entries run `Kopiloom.Agent.exe --shell …` (`ShellCommand`, `ShellRequests`); the registry
  code is `Kopiloom.Protocol\ExplorerMenu`. The settings file (`KopiloomSettings`) is written by the app and
  reread by the agent on `ReloadSettingsRequest`.
- The dashboard's queries use `JournalQueries`, a second read-only SQLite connection, so they never block the
  journal writer.
- `src\Kopiloom.Setup` - NativeAOT `KopiloomSetup.exe`, the installer with the options window. `Release.ps1` appends
  Velopack's `Kopiloom-win-Setup.exe` to it to make `Kopiloom-Setup.exe`. Never run it to install on the dev PC: the
  owner's own Kopiloom is installed there, and it would be updated.
- `src\Assets` - the icon, drawn by `tools\build\Make-Icon.ps1`; every exe embeds it. `Kopiloom.svg` is the same
  drawing: change both together. On the dev PC, the `app-icon` skill has the drawing rules and the check tools.
- `docs\images` - the README's screenshots and download button; [docs/screenshots.md](docs/screenshots.md) says how
  to take the screenshots again without showing personal paths.
- `docs\plans` - the design and one file per round of work; the newest file lists the open items.
- `src\app.manifest` - shared by every exe; turns on long paths.
- `prototype\Copy-Resumable.ps1` - the robocopy script the app grew out of.

## Things that bite

- **WinUI window size:** with the content extended into the title bar, `AppWindow.ResizeClient` adds a
  caption strip the window does not draw. `MiniWindow.FitToContent` sizes the outer window by the frame
  borders instead.
- **XAML type info:** a public property of a control whose type has `required` members (such as
  `JobSnapshot`) breaks the generated `XamlTypeInfo.g.cs`; keep such members internal.
- **Lambda parameter `_`:** inside `x => { _ = Something(); }` with the parameter named `_`, `_ =` assigns to
  the parameter instead of discarding. This has broken the build twice.
- **Agent tests and settings:** `AgentHost` gives each test agent its own `KOPILOOM_SETTINGS`; without it the
  agent reads the user's real settings file and its defaults change the jobs.
- **Run tests with `--blame-hang-timeout`.** Without it a hung test (an engine wait that never ends) blocks the
  run forever instead of failing.
- **Locked screen:** while the owner's screen is locked or off, WinUI draws nothing and every capture is black. The
  UI Automation tree still has every control, its text and its actions; check through that.
- **Editing C# with Python scripts:** in a normal Python string, `\a`, `\b` and `\f` become control characters, which
  has silently broken test paths such as `@"C:\a"`. Use raw strings or double the backslashes.
- **Garbled text in the UI** (`â€œ`, `Â·`): the source file holds text that was decoded as Windows-1252 and saved again
  as UTF-8. Printing it from Python hides this, because the console uses Windows-1252 too; print with `ascii()`.
- **Window captures for checking the UI:** a capture tool must be per-monitor DPI aware
  (`SetThreadDpiAwarenessContext(-4)`), or Windows hands it a scaled-down window size and the image is clipped.
- **"Set up now" in Settings writes the real Explorer entries:** the menu entries live under the user's own registry
  key, which test copies share with the owner's installed Kopiloom. Pressing it in a test copy points the owner's menu
  at that copy.
- **Symbolic links from a network share:** Windows on the dev PC follows links that point to another PC (L2R) but not
  links stored on another PC that point to that PC's own drives (R2L, error 1463). Creating a symbolic link needs admin
  there, so tests cannot make one. The owner's network share has a real one (a 0-byte link in a Meta/Oculus install)
  to copy by hand.

## Rules

- Commit with the repo's local git identity (personal Gmail), never the global one (company email).
- The GitHub repo `Mohamed-Effat/Kopiloom` is public: installed copies update from its releases, which only works
  for a public repo. Everything pushed is visible to anyone.
- `D:\Games\SteamLibrary` is a live Steam library and `\\Neo-PC\Games5\SteamLibrary` holds the
  user's games: never use either for tests or benchmarks.
