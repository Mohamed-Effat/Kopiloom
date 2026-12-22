# Releasing

People install Kopiloom from `Kopiloom-win-Setup.exe` and get later versions automatically from GitHub
Releases. The setup is the same as Co-op Warrior's.

**Every release is built and published on GitHub by the Release workflow** (`.github/workflows/release.yml`).
It runs the tests, then `tools/release/Release.ps1`, on GitHub's Windows runner. Never publish from the dev PC:

- A release downloads the previous release and uploads the new one. On GitHub's runner none of that uses the
  dev PC's connection.
- Building every release on the same kind of machine keeps the delta packages small.
- `Release.ps1 -Publish` refuses to run outside GitHub Actions for these reasons.

**The repository must be public before the first release.** Installed copies check for updates with
Velopack's `GithubSource` without a token, which only sees releases of a public repository. Actions minutes on
standard runners are also free only for public repositories.

Pushing commits does not update anyone; only a published release does. Publishing reaches every user, so a
release happens only when the owner asks for one.

## Make a release

1. **Pick the version** (`major.minor.patch`): patch for fixes, minor for features, major for changes that
   break the journal or the settings file.

2. **Write the release notes** in `docs/release-notes/<version>.md`, for users: what they can do now, what
   changed, then how to install. Without the file the release still goes out, with no notes.

3. **Set the version** in `Directory.Build.props` (`<Version>`) to the same number. The workflow stamps the
   version from its input, but the props file is what a build from source reports.

4. **Optional: test the update on this PC.** This builds locally and uploads nothing.
   ```powershell
   .\tools\release\Release.ps1 -Version 0.2.0
   $env:KOPILOOM_UPDATE_SOURCE = "$PWD\releases"
   & "$env:LOCALAPPDATA\Kopiloom\current\Kopiloom.exe"
   ```
   The installed copy offers the new version (About > Check for updates). Update and restart pauses running
   jobs, stops the agent, installs the new version and starts it again; the jobs carry on by themselves. When
   `releases\` also holds the previous version's full package, the build makes a delta.

5. **Commit and push** to `main`. The workflow builds what is on `main`.

6. **Run the workflow.** Actions tab > Release > Run workflow, enter the version. Or:
   ```powershell
   gh workflow run release.yml -f version=0.2.0                 # publishes when done
   gh workflow run release.yml -f version=0.2.0 -f draft=true   # leaves a draft to publish by hand
   gh run watch
   ```

7. **Check the release** at `https://github.com/Mohamed-Effat/Kopiloom/releases`:
   ```powershell
   gh release view v0.2.0 --json isDraft,tagName,targetCommitish,assets --jq '{isDraft,tagName,targetCommitish,assets:[.assets[].name]}'
   ```
   It has `Kopiloom-win-Setup.exe`, `Kopiloom-<version>-full.nupkg`, a delta package after the first release,
   `Kopiloom-win-Portable.zip`, `RELEASES` and `releases.win.json`.

## When the workflow fails

- Read the log: `gh run view --log-failed`.
- A failure during upload can leave a draft release with some files. Delete it before running again:
  `gh release delete v0.2.0 --yes`, and the tag if one was made: `git push origin :refs/tags/v0.2.0`.
- Fix the cause, push, and run the workflow again with the same version.

## Taking a release back

Installed copies update to the newest published release. To stop a bad one, publish a fixed version with a
higher number; never reuse a version number.

## Building on the dev PC

For tests only (step 4 above), never to publish.

- .NET 10 SDK, Visual Studio 2022 with the C++ tools (NativeAOT links with MSVC), and
  `dotnet tool install -g vpk --version 1.2.161`. `vpk`, the `Velopack` package in
  `src/Kopiloom.App/Kopiloom.App.csproj` and the vpk the workflow installs must stay on the same version.
- `.\tools\release\Release.ps1 -Version X.Y.Z` writes to `releases\` (ignored by git).
- `tools\build\Publish-Dev.ps1` builds a portable folder (`dist\`), with no installer and no updates.

## What users see

- **Install:** Setup.exe shows a splash, installs to `%LocalAppData%\Kopiloom` without an admin prompt, adds
  a Start menu shortcut and an entry in Settings > Apps, adds the Explorer menu entries and the logon entry,
  then opens the dashboard.
- **Data:** the journal, settings and logs live in `%AppData%\Kopiloom` and `%LocalAppData%\Kopiloom\logs`,
  and survive updates. Uninstalling keeps the journal and settings, so a reinstall can carry on with paused jobs.
- **Updates:** checked when the dashboard opens, at most once every 20 hours (About page: turn off, or check
  now). A banner offers Update and restart. Running jobs are paused for the update and carry on after it.
- **Uninstall:** pauses every job, stops the agent, removes the Explorer menu entries and the logon entry.
- **SmartScreen:** Setup.exe is not code-signed, so Windows may show "Windows protected your PC";
  More info > Run anyway.

## Notes

- Download links can point to `releases/latest/download/Kopiloom-win-Setup.exe`; Velopack names the file from
  `--packId`, so keep it `Kopiloom`.
- The install hooks run `Kopiloom.exe` with Velopack's own arguments; `Program.Main` hands those to Velopack
  before anything else. See `src/Kopiloom.App/InstallHooks.cs`.
