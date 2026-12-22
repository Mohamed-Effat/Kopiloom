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

Download `Kopiloom-win-Setup.exe` from the [latest release](https://github.com/Mohamed-Effat/Kopiloom/releases/latest)
and run it. Windows may warn about an unknown publisher: choose More info, then Run anyway.

## Command line

`kopi.exe` is installed next to the app:

```
kopi copy <source>... <destination> [--workers N] [--verify] [--conflict skip|overwrite|older|keep-both]
kopi move <source>... <destination> [...]
kopi jobs | watch <job> | pause <job|all> | resume <job|all> | cancel <job> | retry <job> | errors <job>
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
