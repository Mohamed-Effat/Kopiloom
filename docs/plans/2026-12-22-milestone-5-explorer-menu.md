# Milestone 5: the Explorer menu

- Date: 2026-12-22
- Status: Done, apart from the manual checks in [Testing](#testing)
- Main plan: [2026-12-22-kopiloom-app.md](2026-12-22-kopiloom-app.md)

## Entries

Classic right-click menu entries, registered for the current user under `HKCU\Software\Classes`, so no admin
prompt is needed. On Windows 11 they are under Show more options.

| Entry | Shown on | Command |
|---|---|---|
| Kopiloom: Copy to… | files (`*`), folders (`Directory`) | `Kopiloom.Agent.exe --shell pick copy "%1"` |
| Kopiloom: Move to… | files, folders | `Kopiloom.Agent.exe --shell pick move "%1"` |
| Kopiloom: Copy | files, folders | `Kopiloom.Agent.exe --shell clip copy "%1"` |
| Kopiloom: Cut | files, folders | `Kopiloom.Agent.exe --shell clip cut "%1"` |
| Kopiloom: Paste here | folders, folder background (`%V`), drives | `Kopiloom.Agent.exe --shell paste "%1"` |

- **The agent exe runs the commands.** It is a windowed NativeAOT program, so no console window flashes up,
  and it starts in milliseconds. In `--shell` mode it passes the item to the running agent (starting it if
  needed) and exits. `kopi.exe` is a console program and would flash a console for every item.
- **One process per selected item.** Explorer runs a classic entry's command once per item.
  `MultiSelectModel=Player` keeps the entry visible when more than 15 items are selected.
- **Grouping.** For Copy to and Move to, the agent gathers items that arrive less than 400 ms apart (5 s at
  most) into one group. The first process gets the whole group, writes it to a temporary list file and starts
  `Kopiloom.exe --copy-to @<list>`; the others exit at once. For Copy and Cut, items less than 1 s apart form
  one selection, which replaces the previous one. Paste here starts one job with the selection, forgets a
  cut, and opens the small window on that job.
- **Drive roots.** Explorer passes `"D:\"`, whose backslash escapes the closing quote, so the program sees
  `D:"`. `ExplorerMenu.CleanPath` turns it back into `D:\`.

## Showing and hiding

- Settings has one switch for all entries and one per entry. A change saves the settings and adds or
  deletes the registry keys at once; Explorer picks it up the next time a menu opens.
- The settings store the entries the user turned off (`hiddenMenuEntries`), so entries added by a later
  version start shown.
- When the registry does not match the settings, or points at another copy of Kopiloom (a portable build, or
  one in another folder), the page says so and offers Set up now.
- `kopi menu on|off|status` does the same from the command line.
- Setup registers the entries the settings allow; each update registers them again; uninstall removes them.

## Steps

- [x] `ExplorerMenu`: register, unregister, compare with the settings
- [x] Agent `--shell` mode; pick grouping, clipboard and paste requests
- [x] App: `--copy-to @list`, `--show <job>`, foreground hand-over to the running instance
- [x] Settings page switches and `kopi menu`
- [x] Agent tests for grouping and paste; the shell commands run by hand against a test agent

## Testing

The shell commands were run by hand against a test agent: three Copy to commands at once opened one picker
for three items, and Copy on two items then Paste here copied both as one job. The registry entries themselves
were not added on the dev PC by these checks; trying them in Explorer is in the test list for the owner.
