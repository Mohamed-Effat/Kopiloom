# Milestone 6: installer and updates

- Date: 2026-12-22
- Status: Done, apart from the first release, which waits for the owner
- Main plan: [2026-12-22-kopiloom-app.md](2026-12-22-kopiloom-app.md)

## What was built

- **Velopack 1.2.161**, the same version as Co-op Warrior. `Program.Main` runs `VelopackApp.Build().Run()`
  before anything else, with four hooks (`InstallHooks.cs`):
  - after install: register the Explorer entries the settings allow, and the logon entry
  - after update: register the entries again, and point the logon entry at this version if it is on
  - before update: stop the agent, leaving running jobs marked as running so they resume
  - before uninstall: pause every job, stop the agent, remove the entries and the logon entry
- **One package** holds `Kopiloom.exe` (the main exe), `Kopiloom.Agent.exe` and `kopi.exe`.
  `Release.ps1` publishes all three into one folder with `Publish-Dev.ps1`, then packs it.
- **Updater** (`Updater.cs`), copied from Co-op Warrior: checks GitHub when the dashboard opens, at most once
  every 20 hours, or now from About. `KOPILOOM_UPDATE_SOURCE` points it at a local `releases\` folder.
- **Updating while jobs run.** Update and restart asks first when jobs are running: "Pause N jobs and update?".
  It then sends `ShutdownRequest(KeepJobsActive: true)`, waits for the agent to exit, and lets Velopack
  restart into the new version. The new app starts the agent, which resumes the jobs.
- **About page:** version, updates, the libraries used, and the license with `THIRD-PARTY-NOTICES.txt`.
- **Release workflow** (`.github/workflows/release.yml`): runs both test suites, then `Release.ps1 -Publish`.
  `docs/releasing.md` has the steps.

## Steps

- [x] Velopack entry point and hooks
- [x] Updater, About page, update banner, pausing jobs for an update
- [x] Release.ps1, release workflow, releasing.md, release notes for 0.1.0, THIRD-PARTY-NOTICES.txt
- [x] A local Setup.exe built with `Release.ps1 -Version 0.1.0` (not installed on the dev PC)
- [ ] Make the repository public, then run the Release workflow for 0.1.0 (when the owner asks)
