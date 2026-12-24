<p align="center">
  <img src="src/Assets/Kopiloom.png" width="96" height="96" alt="Kopiloom icon">
</p>

<h1 align="center">Kopiloom</h1>

<p align="center">
  <b>Copy and move files on Windows, even over a shaky network.</b><br>
  If the network drops, the app closes or the PC restarts, Kopiloom carries on from where it stopped.
</p>

<p align="center">
  <a href="https://github.com/Mohamed-Effat/Kopiloom/releases/latest/download/Kopiloom-Setup.exe">
    <img src="docs/images/download.svg" width="380" height="76" alt="Download Kopiloom for Windows">
  </a>
</p>

<p align="center">
  Free for personal use · No admin rights needed · Updates itself
</p>

<p align="center">
  <img src="docs/images/dashboard.png" width="860" alt="The Kopiloom dashboard, with a copy in progress and two finished jobs">
</p>

## What it does

Kopiloom copies and moves files and folders, and it is built for network shares in particular. When you move
files, **Kopiloom deletes a source file only after its copy is safely on the destination disk.**

- **It carries on after an interruption.** When the network drops, a job waits and then carries on by itself.
  After a crash, a closed window, a restart or a power cut, the job resumes from where it stopped. For a large
  file, it resumes from the last piece that was safely written.
- **It is in Explorer's right-click menu.** The menu has Kopiloom: Copy to…, Move to…, Copy, Cut and Paste here.
  You can turn each entry off in Settings.
- **A small window shows each job.** It has a progress bar for every job, and a details panel with a speed graph.
- **A dashboard shows every job.** For each job you see:
  - the progress of each folder
  - the files that failed, with Retry and Skip
  - a speed chart
  - a report you can save as a Markdown file

  The dashboard also has a page for starting new jobs, and the settings.
- **It is fast over the network.** In the first tests, it was as fast as robocopy on small files and about 50%
  faster on large files.
- **It installs for your user account only**, with no admin prompt, and it updates itself from GitHub Releases.

## Screenshots

**The small window** shows a job while it runs. The arrow button opens the details and the speed graph.

<img src="docs/images/small-window.png" width="552" alt="The small window copying videos to a USB drive, at 36% with the speed graph open">

**When a different file with the same name is already there**, Kopiloom asks what to do, the way Windows does:
Replace, Skip or Keep both. You can answer for one file, or for all of them at once. The other files keep copying
while Kopiloom waits for your answer.

<img src="docs/images/file-already-there.png" width="552" alt="Kopiloom asking what to do with a photo that is already in the backup folder">

**Copy to…** in Explorer's right-click menu opens this window. It lists the folders you copied to recently.

<img src="docs/images/copy-to.png" width="552" alt="The Copy to window, with two recent destination folders">

## Install

1. Download **Kopiloom-Setup.exe** with the button above, or from the
   [latest release](https://github.com/Mohamed-Effat/Kopiloom/releases/latest).
2. Run it. It asks you:
   - where to install Kopiloom
   - whether to add shortcuts on the desktop and in the Start menu
   - whether to start Kopiloom when you sign in. Kopiloom needs this to carry on with jobs after a restart.
   - whether to add Kopiloom to Explorer's right-click menu

No admin rights are needed.

Windows may warn you that the publisher is unknown, because the installer is not signed yet. To install anyway,
choose **More info**, then **Run anyway**.

**To update**, run the installer again on a PC that already has Kopiloom. It updates the installed copy where it
is, and keeps your jobs and settings. Kopiloom also checks for updates by itself.

### Installing from scripts and tools

`Kopiloom-Setup.exe` also takes its choices on the command line. This lets tools such as deployment scripts install
Kopiloom without showing any window:

```
Kopiloom-Setup.exe --silent [options]
```

| Option | What it does |
|---|---|
| `--silent`, `-s` | Installs without showing any window. |
| `--install-dir <folder>` | Installs in this folder. The default is `%LocalAppData%\Kopiloom`. When Kopiloom is already installed, this option is ignored and the installed copy is updated where it is. |
| `--no-desktop-shortcut` | Adds no shortcut on the desktop. |
| `--no-start-menu-shortcut` | Adds no shortcut in the Start menu. |
| `--no-autostart` | Does not start Kopiloom when you sign in. |
| `--no-explorer-menu` | Does not add Kopiloom to Explorer's right-click menu. |
| `--no-launch` | Does not open Kopiloom when the install finishes. |
| `--log <file>` | Writes the installer's log to this file. |
| `--help` | Lists the options. |

The exit code tells you what happened:

- **0**: Kopiloom was installed.
- **1**: Kopiloom was not installed.
- **2**: an option was not recognized.

For example:

```
Kopiloom-Setup.exe --silent --install-dir "D:\Apps\Kopiloom" --no-desktop-shortcut --no-launch
```

Each release also has `Kopiloom-win-Setup.exe`. This is the plain installer that the options window runs. It
installs with every default, and it takes only `--silent`, `--installto <folder>` and `--log <file>`.

To uninstall without a window, run:

```
"%LocalAppData%\Kopiloom\Update.exe" --uninstall --silent
```

If you installed Kopiloom in another folder, use `Update.exe` in that folder instead.

## Command line

`kopi.exe` is installed next to the app:

```
kopi copy <source>... <destination> [--workers N] [--verify] [--conflict ask|skip|overwrite|older|keep-both|fail] [--queue]
kopi move <source>... <destination> [...]
kopi jobs | watch <job> | pause <job|all> | resume <job|all> | cancel <job> | retry <job> | errors <job>
kopi resolve <job> replace|skip|keep-both [--first]   # answer for files already at the destination
kopi menu on|off|status      # Explorer menu entries
kopi autostart on|off        # start at sign-in, which resuming after a restart needs
```

## Building

- [CLAUDE.md](CLAUDE.md) has the build and test commands.
- [docs/plans](docs/plans) has the design.
- [docs/releasing.md](docs/releasing.md) explains how releases are made.

`prototype/Copy-Resumable.ps1` is the robocopy script that the app grew out of.

## License

Kopiloom is free for noncommercial use under the [PolyForm Noncommercial License 1.0.0](LICENSE.md). This covers
personal and hobby use, charities, schools, public research and government.

To sell Kopiloom, or to use it for commercial purposes, you need a separate license from the author.
[docs/decisions/0001-noncommercial-license.md](docs/decisions/0001-noncommercial-license.md) explains why.
