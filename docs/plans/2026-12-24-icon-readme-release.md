# Icon, README and the first public release

- Date: 2026-12-24
- Status: Done, apart from the checks the owner runs and the open items below
- Main plan: [2026-12-22-kopiloom-app.md](2026-12-22-kopiloom-app.md)

## What changed

- **New icon:** two braided strands, the original and its copy, each ending in an arrow. The owner picked it from
  30 samples in two rounds. The owner liked ideas tied to the name, copy + loom, best.
  - `src\Assets\Kopiloom.svg` is the drawing. `tools\build\Make-Icon.ps1` draws the same thing with GDI+ and writes
    `Kopiloom.ico` (16 to 256 px) and `Kopiloom.png` (256 px). A change to one belongs in the other.
  - Where one strand passes over the other, the strand on top is redrawn along its exact sub-curve over a wider cut
    in the tile's gradient. A straight piece there leaves visible kinks, which the owner saw as rough edges in the
    first version.
  - Each strand has a short straight run before its arrowhead. Without it, the strand is still turning where it
    meets the head and leaves a notch under it.
  - Each size is drawn at 4x and scaled down. Sizes under 256 px are stored as 32-bit bitmaps, because .NET's
    `System.Drawing.Icon` misreads small PNG entries.
- **Icons after an update:** the shortcuts, the Settings > Apps entry and the Explorer menu take their icon from
  paths under `current\` that stay the same across versions, and Explorer caches icons by path. The install and
  update hooks (`InstallHooks.RefreshShellIcons`) now send `SHCNE_ASSOCCHANGED`, so Explorer reloads them.
- **README:** a short summary at the top, a download button (`docs/images/download.svg`) that gets
  `Kopiloom-Setup.exe` from the latest release, and four screenshots of the real app. How they were taken, and how
  to take them again: [docs/screenshots.md](../screenshots.md).
- **The repo is public** and **0.2.0 is the first GitHub release** (tag `v0.2.0`). Installed copies now update
  from GitHub. The next release needs a higher version number.

## Checks the owner runs

- Install fresh from the README's download button: the new icon shows in the installer, the shortcuts, the taskbar,
  the tray, Settings > Apps and Explorer's right-click menu.
- When 0.2.1 or later is released, update from 0.2.0 and check that the icons change everywhere without signing out.

## Open items

- **The dashboard's speed chart barely draws.** During a running job, the chart in the job details shows only a
  thin line at its right edge, even after 20 to 30 seconds. The small window's graph draws normally. Seen while
  taking the README screenshots; not looked into yet.
- **The 16 px icon is soft.** It is readable but blurry. A simpler drawing for 24 px and under (thicker strokes, no
  gaps at the crossings) would make it crisper.
- **Code signing** is not set up, so SmartScreen warns about an unknown publisher. The owner decided on 2026-12-23
  not to get a certificate for now. See docs/releasing.md.
