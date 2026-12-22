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
- `tools\build\Publish-Dev.ps1` publishes `kopiloom.exe` and `Kopiloom.Agent.exe` with NativeAOT into `dist\`,
  where the CLI finds the agent. For manual tests, set `KOPILOOM_PIPE` and `KOPILOOM_JOURNAL` so they do not
  touch the user's real agent and jobs.
- `kopiloom.exe` keeps its journal in `%AppData%\Kopiloom\journal.db`. Set `KOPILOOM_JOURNAL` to another
  path for manual tests so they do not mix with real jobs.
- `tests\Kopiloom.Bench` (`kopiloom-bench.exe`) times robocopy or Kopiloom on one tree and checks the copy.
  It writes each run into a new folder under `--dest` and appends to `bench-results.csv`; it never deletes.

## Layout

- `src\Kopiloom.Core` - engine (scan, copy, journal, Win32 interop). No UI and no pipe.
- `src\Kopiloom.Protocol` - pipe messages shared by the agent, CLI and app.
- `src\Kopiloom.Agent` - NativeAOT background process that runs every job: pipe server, queue by disk,
  keep-awake, tray icon, logs in `%LocalAppData%\Kopiloom\logs`.
- `src\Kopiloom.Cli` - NativeAOT `kopiloom.exe`, called by Explorer's menu entries.
- `src\Kopiloom.App` - WinUI 3 app (`Kopiloom.exe`), the main exe for Velopack.
- `src\app.manifest` - shared by every exe; turns on long paths.
- `prototype\Copy-Resumable.ps1` - the robocopy script the app grew out of.

## Rules

- Commit with the repo's local git identity (personal Gmail), never the global one (company email).
- The GitHub repo `Mohamed-Effat/Kopiloom` stays private until the build is finished.
- `D:\Games\SteamLibrary` is a live Steam library and `\\Neo-PC\Games5\SteamLibrary` holds the
  user's games: never use either for tests or benchmarks.
