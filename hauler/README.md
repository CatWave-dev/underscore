# Hauler

Copy or move files and folders, each to its own destination, faster than Explorer. Terminal look, mouse friendly.

**Start it:** `app\Hauler.exe` (needs the .NET 10 desktop runtime).

**Give it to someone:** send `dist\Hauler.exe`. One file, about 59 MB, nothing to install (64-bit
Windows 10 or 11). It is not signed, so Windows shows a blue warning the first time: More info > Run anyway.
Rebuild it with `tools\publish.ps1`.

![the window](docs/shot-running.png)

## Using it
1. Add things: drop files or folders anywhere in the window, `+ files`, `+ folder`, `paste` (Ctrl+V, after copying in
   Explorer), or type a path on the `add>` line. Paths given on the command line are added too.
2. Say where each line goes (`dst`): type or paste a folder, `browse`, `recent`, or drop a folder on the field.
   `send all to...` sets every line at once. The item is placed INSIDE that folder (`F:\a\photos` -> `G:\backup`
   gives `G:\backup\photos`).
3. `copy` or `move` per line (`everything:` sets them all, for this session: every start is copy). Move removes the
   original once its copy is confirmed.
4. `[ START ]`. Pause, carry on and stop at any time.

Keys: F5 start  ·  space pause / carry on  ·  esc twice stop  ·  ctrl+v paste  ·  ctrl+o files  ·  ctrl+shift+o folders.
On lines: double-click opens it (the result once done), ctrl+enter shows it in its folder, ctrl+c copies the paths,
right-click: show in its folder, copy path, change where it goes, take off the list.
Click a line's empty part to select it (Ctrl / Shift + click, Ctrl+A for more): Del takes the selected lines off the
list, Enter or F2 picks where they go. The footer shows only the keys that work right now. When a run ends, click
its end line to see the result in Explorer.

## What it does for you
- **Fast**: several files at once for small files, unbuffered copy for big ones, a move on the same drive is a
  rename (instant), work starts while the files are still being listed. Fewer threads when a hard drive is involved.
- **Time left by file size**: tiny / small / medium / large files each have their own measured pace; the table shows
  what is left, the pace and the time for each, plus the total and the finish time.
- **If a file is already there**: skip, newer wins, replace, keep both (`name (2)`). "replace" and "newer wins" hold
  for that window only: every start is "skip" (or "keep both" if that was the last choice). A file that is already
  identical is never copied again, so starting the same job twice just continues it.
- **check every copy**: re-reads both files after each copy.
- **easy on the PC**: two threads at low priority. **threads**: auto, or 1 to 32.
- **exclude**: names to skip, wildcards allowed (`*.tmp;Thumbs.db;node_modules`). Empty at every start; the end line
  says how many it skipped.
- Free space of each destination, a warning before starting when it does not fit.
- Files in use are retried, then reported; the rest goes on. Press start again to retry only what is left.
- Live log, speed graph, taskbar progress, the PC stays awake during a run, the taskbar blinks when it is done.
- A report of each run in `app\logs\`. Settings and recent destinations in `app\settings.json`.

## Measured (2026-12-11)
- 20,000 small files: Explorer 41.7 s, Hauler 5.1 s (8x). Big files: same as Explorer, the disk is the limit.
- Time left on a mixed job: off by about 3 to 7 % of the run; a plain MB/s estimate on the same job: about 350 %.

## Safety
- A move never loses a file: the original is removed only after its copy is confirmed (same size, and unchanged
  since it was listed; every byte with "check every copy"). If anything goes wrong the original stays.
- Files of 1 MB and more are written as `name.<random>.hauler-part` and renamed when complete, so a half-written
  file never looks finished.
- Folders are only removed when empty. Links (junctions) are never followed and are left in place.
- A destination that is really the source (through a link, a subst drive, another spelling) is refused.
- Two lines that put the same name in the same place never replace each other: both are kept.
- Stopping loses nothing: every file is either at the source or at the destination.

## Building and checking
- `tools\check.ps1` builds, runs the engine tests (57 checks), drives the real window off screen (11 checks), redraws
  the pictures in `docs\`, and ends with `CHECK PASS`. It needs a second drive for the move tests
  (default `%TEMP%\hauler-test`, change with `-Other`).
- `tools\bench.ps1` measures Hauler against Explorer's own copy engine and robocopy. `tools\eta-trace.ps1` prints
  the time estimate against the truth, twice a second.
- `tools\make-icon.ps1` redraws the icon.
- Source in `src\`.
