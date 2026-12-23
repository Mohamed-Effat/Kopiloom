# Kopiloom

A Windows app for copying and moving files and folders, including from network shares, that picks up
where it left off after a network drop, a closed app or a restart. Moving deletes a source file only
after its copy is safely on the destination disk.

## What it does

- **Carries on after anything.** When the network drops, a job waits and carries on by itself. After a crash, a
  closed window, a restart or a power cut, it resumes from where it stopped, down to the last durable chunk of a
  large file.
- **Explorer's right-click menu:** Kopiloom: Copy to…, Move to…, Copy, Cut and Paste here. Each can be turned off
  in Settings.
- **A small window** with a progress bar per job, and a details panel with a speed graph.
- **A dashboard** with every job: folder-by-folder progress, the files that failed with Retry and Skip, a speed
  chart, a Markdown report, a page to start new jobs, and the settings.
- **Fast over the network:** level with robocopy on small files and about 50% faster on large ones in the first
  benchmarks.
- **Installs per user** with no admin prompt, and updates itself from GitHub Releases.

## Install

Download `Kopiloom-Setup.exe` from the [latest release](https://github.com/Mohamed-Effat/Kopiloom/releases/latest)
and run it. It asks where to install, whether to add desktop and Start menu shortcuts, whether to start Kopiloom
when you sign in (needed to carry on with jobs after a restart), and whether to add Kopiloom to Explorer's
right-click menu. No admin rights are needed. Windows may warn about an unknown publisher: choose More info, then
Run anyway.

Running it again on a PC that has Kopiloom updates that copy in place, keeping jobs and settings.

### Installing from scripts and tools

`Kopiloom-Setup.exe` takes its choices on the command line, so tools such as deployment scripts can install
Kopiloom without any window:

```
Kopiloom-Setup.exe --silent [options]
```

| Option | What it does |
|---|---|
| `--silent`, `-s` | Install without showing any window |
| `--install-dir <folder>` | Install in this folder (default `%LocalAppData%\Kopiloom`); ignored when Kopiloom is already installed, which is updated where it is |
| `--no-desktop-shortcut` | No shortcut on the desktop |
| `--no-start-menu-shortcut` | No shortcut in the Start menu |
| `--no-autostart` | Do not start Kopiloom at sign-in |
| `--no-explorer-menu` | Do not add Kopiloom to Explorer's right-click menu |
| `--no-launch` | Do not open Kopiloom when the install finishes |
| `--log <file>` | Write the installer's log to this file |
| `--help` | List the options |

The exit code is 0 when Kopiloom was installed, 1 when it was not, and 2 for an unknown option. For example:

```
Kopiloom-Setup.exe --silent --install-dir "D:\Apps\Kopiloom" --no-desktop-shortcut --no-launch
```

The release also has `Kopiloom-win-Setup.exe`, the plain installer the options window runs. It installs with every
default and takes only `--silent`, `--installto <folder>` and `--log <file>`.

To uninstall without a window: `"%LocalAppData%\Kopiloom\Update.exe" --uninstall --silent` (or the same under
the folder chosen at install).

## Command line

`kopi.exe` is installed next to the app:

```
kopi copy <source>... <destination> [--workers N] [--verify] [--conflict ask|skip|overwrite|older|keep-both|fail] [--queue]
kopi move <source>... <destination> [...]
kopi jobs | watch <job> | pause <job|all> | resume <job|all> | cancel <job> | retry <job> | errors <job>
kopi resolve <job> replace|skip|keep-both [--first]   # answer files already at the destination
kopi menu on|off|status      # Explorer menu entries
kopi autostart on|off        # start at sign-in, which resuming after a restart needs
```

## Building

See [CLAUDE.md](CLAUDE.md) for the build and test commands, [docs/plans](docs/plans) for the design, and
[docs/releasing.md](docs/releasing.md) for releases.

`prototype/Copy-Resumable.ps1` is the robocopy script the app grew out of.

## License

Kopiloom is free for noncommercial use under the [PolyForm Noncommercial License 1.0.0](LICENSE.md):
personal and hobby use, charities, schools, public research and government. Selling it, or using it for
commercial purposes, needs a separate license from the author. See
[docs/decisions/0001-noncommercial-license.md](docs/decisions/0001-noncommercial-license.md) for why.
