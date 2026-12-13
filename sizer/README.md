# Sizer

Shows what takes the space on a drive or in a folder, points at what looks like junk, and hands what you tick to
Hauler to move it elsewhere. Same family as Hauler: terminal look, amber, icon `%_`.

**Start it:** `app\Sizer.exe` (needs the .NET 10 desktop runtime), or the one-file `dist\Sizer.exe`
(about 59 MB, nothing to install; that is the one on the desktop and the one to give to people).

![the window](docs/shot-scan.png)

## Using it
1. Click a drive, type a folder on the `scan>` line, `browse`, or drop a folder on the window. `[ SCAN ]`.
2. **folders** (top left): what is in the current folder, biggest first. Enter or double click goes in, Backspace or
   `up` goes back. Click the column names to sort. `LOOKS LIKE` says what a folder seems to be (`cache`, `temp`,
   `build`, `backup`...), and `↓ 12 GB` on an ordinary folder means "12 GB of that kind sits somewhere inside".
3. **map** (right, full height): the same folder as blocks, as big as what they hold. Amber = ordinary, green =
   looks like it could go (a block turns greener the more of it could go), red outline = look first. Click a block
   to go in.
4. **Move one thing**: click it, then `[ MOVE WITH HAULER ]`. The bottom left says what the button will act on.
5. **Move several**: tick them (Space, or the `[ ]` box). They show up in **to move** (bottom left), each with its
   own `to` field: type, paste, `browse`, or drop a folder on it. `same place for all` at the very bottom fills every line at
   once (with `same folders` the layout is kept: `F:\a\b\cache` goes into `<place>\a\b`, so it can be put back); a
   line you placed by hand keeps its place. To give the same place to a few lines only, highlight them (Ctrl or
   Shift + click) and `browse` on one of them.
   Hauler then opens with those lines ready, set to move. Nothing happens until you press start there.
6. **could go** (the switch next to `selected`): every folder of the scan that looks like junk, biggest first, with
   a reason. Tick from there too; double click jumps to the folder.
7. **Right click** a line or a block: go in, tick, move with Hauler, show in Explorer, copy path, delete.

Keys: Enter go in · Backspace up · Space tick · Del delete · F5 scan again · Esc stop / cancel.

## Deleting
Right click > `delete...` (or Del). Sizer asks first, in red, with the size and the number of files.
- It goes to the **Recycle Bin**, the way Explorer does it, so it can be restored. If Windows cannot recycle it (too
  big for the bin), Windows itself asks before anything is destroyed: Sizer never answers that for you.
- Refused: whole drives, drives without a Recycle Bin (USB sticks, network), Windows and Program Files and
  everything in them, your profile folder and Desktop / Documents / Downloads... themselves (what is inside them
  can be deleted), the folder Sizer runs from, links, folders it cannot read.
- One thing at a time. After a delete the sizes on screen are corrected without a new scan.

## What the flags mean (and how far to trust them)
They are a guess from the folder's NAME and from what sits next to it (a `target` next to a `Cargo.toml`, a
`Library` inside a Unity project, `node_modules`, `.venv`, `temp`, `cache`, `logs`, anything with the word
`backup` or `old`...). So:
- `cache?` in red with "a few huge files" = probably NOT junk (a disk image, an encrypted container, a game data file).
- `! git work inside` = someone's source code lives in there. Open it before moving it.
- Nothing is ever ticked for you. Sizer never moves anything itself (Hauler does), and it deletes only what you
  right-click and confirm.

## Good to know
- A full scan of a 3.7 TB NVMe drive with 4.5 million files took 60 seconds (12 threads; 2 on a hard drive).
- Sizes are what the files say they are. Files that are hard-linked twice are counted twice, so a total can be a
  little above what the drive reports.
- Folders Windows keeps for itself (`System Volume Information`...) show as `locked`: start Sizer as administrator
  to see inside.
- Links (junctions) are shown as `link` and never followed.
- The hand-off needs Hauler 0.2 or later. Sizer looks for `Hauler.exe` next to itself, in `..\hauler\app`, then on
  the desktop, and asks once if it finds none.

## Building and checking
- `tools\check.ps1`: build, scanner tests (46 checks, one of them a real trip to the Recycle Bin with the test's own
  folder), the real window driven off screen (26 checks), pictures in `docs\`. Ends with `CHECK PASS`.
- `tools\publish.ps1`: the one-file `dist\Sizer.exe`. `tools\make-icon.ps1`: the icon (takes any character and
  colour, for the next tool of the family).
- `Sizer.exe --scan "<folder>" "<report.txt>"`: a scan without the window, written as text.
