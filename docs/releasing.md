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
   It has `Kopiloom-Setup.exe` (the installer with the options window), `Kopiloom-win-Setup.exe` (Velopack's own),
   `Kopiloom-<version>-full.nupkg`, a delta package after the first release, `Kopiloom-win-Portable.zip`, `RELEASES`
   and `releases.win.json`.

## When the workflow fails

- Read the log: `gh run view --log-failed`.
- A failure during upload can leave a draft release with some files. Delete it before running again:
  `gh release delete v0.2.0 --yes`, and the tag if one was made: `git push origin :refs/tags/v0.2.0`.
- Fix the cause, push, and run the workflow again with the same version.

## The two installers

- `Kopiloom-Setup.exe` is `src\Kopiloom.Setup` (NativeAOT, about 4 MB) with Velopack's `Kopiloom-win-Setup.exe`
  appended, followed by the appended file's length and the marker `KOPISETP`. `Release.ps1` joins them. It shows the
  options window, or takes the options on the command line (README, "Installing from scripts and tools"), writes the
  choices to the settings file, stops a running agent with its jobs left to resume, and runs Velopack's setup with
  `--silent --installto <folder>`.
- When Kopiloom is already installed it always passes the existing folder: Velopack's setup without `--installto`
  installs a second copy in the default folder.
- Velopack's setup does not start the app after a silent install, so `Kopiloom-Setup.exe` starts it.
- The shortcuts are Velopack's (desktop and Start menu); the app removes the ones the settings turn off each time it
  starts, so an update cannot bring one back.

## Code signing

Not set up. On 2026-12-23 the owner decided not to get a certificate for now, so leave this alone unless they bring
it up again. Without it, SmartScreen shows "Windows protected your PC" for both installers until enough people
have run them. A certificate does not remove that warning at once either: SmartScreen still builds a reputation
for the publisher, but a signed file builds it faster and keeps it across versions.

**What the owner needs to do:** get a code-signing certificate in their own name. A certificate authority checks the
owner's identity (a passport or national ID), so nobody else can do this step. The choices:

- **Azure Trusted Signing** (Microsoft): about US$10 a month, signs in the cloud, works well with GitHub Actions.
  Individual developers can use it only in some countries; check the current list before choosing it.
- **An OV code-signing certificate** from a certificate authority such as Certum, Sectigo or SSL.com: roughly
  US$60–300 a year. Since June 2023 the key must stay on a hardware token or in the authority's cloud signing
  service. To sign on GitHub's runner, pick one with a cloud signing service (for example SSL.com eSigner or Certum
  SimplySign), not a USB token.

**Then, to turn signing on:** add a repository secret `KOPILOOM_SIGN_PARAMS` with signtool.exe's options for that
certificate. The workflow passes it to `Release.ps1`, which gives it to `vpk pack --signParams` (the app's files and
`Kopiloom-win-Setup.exe`) and signs `Kopiloom-Setup.exe` with the Windows SDK's signtool. A cloud signing service may
also need its own login step in the workflow (for Azure Trusted Signing, `azure/login` and the signing client);
add it when the certificate is chosen.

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

- **Install:** Kopiloom-Setup.exe asks for the folder (default `%LocalAppData%\Kopiloom`), the shortcuts, starting
  at sign-in and the Explorer menu entries, installs without an admin prompt, adds an entry in Settings > Apps, then
  opens the dashboard.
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
