# Kopiloom

A Windows app for copying and moving files and folders, including from network shares, that picks up
where it left off after a network drop, a closed app or a restart. Moving deletes a source file only
after its copy is safely on the destination disk.

Status: planning. See [docs/plans/2026-12-22-kopiloom-app.md](docs/plans/2026-12-22-kopiloom-app.md).

`prototype/Copy-Resumable.ps1` is the robocopy script the app grows out of. It copies a folder tree in
resumable units and writes a live `PROGRESS.md` next to itself:

```powershell
powershell -ExecutionPolicy Bypass -File .\prototype\Copy-Resumable.ps1 -Source '\\server\share\folder' -Destination 'D:\folder'
```

## License

Kopiloom is free for noncommercial use under the [PolyForm Noncommercial License 1.0.0](LICENSE.md):
personal and hobby use, charities, schools, public research and government. Selling it, or using it for
commercial purposes, needs a separate license from the author. See
[docs/decisions/0001-noncommercial-license.md](docs/decisions/0001-noncommercial-license.md) for why.
