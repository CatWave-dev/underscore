# Squeezer

`<_` make files and folders smaller. Part of the Underscore family; it is inside `Underscore Setup.exe`, and it can
be built on its own (`tools\publish.ps1` -> `dist\Squeezer.exe`).

![the window](docs/shot-ready.png)
![the picker](docs/shot-picker.png)

## Using it
- Drop folders and files anywhere in the window. Each line starts with the obvious thing:
  a **folder or file** is packed into a `.7z`; an **archive** is unpacked; a **picture, gif, video or sound** is
  made smaller in its own format.
- The `-> ...` button on a line changes that. Above the list there is one button per kind of line ("3 folders ->
  7z") that sets them all; or select lines like in Explorer and use any of their buttons.
- Media: `half`, `a quarter`, or a size (presets, or type a number and click the unit for MB / KB). The result is
  `name (smaller).ext`, as good as that size allows, and measured.
- Packing: `7z` (smallest) or `zip` (opens everywhere), effort fast / normal / smallest, "check each archive after"
  (on), and "these N in ONE archive" when several lines are chosen.
- `[ SQUEEZE ]` (F5). Space pauses, Esc stops. Results go next to each original, or into one folder you choose.

## What it never does
- It never deletes, moves or changes your files or folders. A result never overwrites anything (`name (2)`).
- A stopped or failed line leaves nothing behind. An archive that tries to write outside its folder is refused.
- No network.

## Building and checking
- `tools\check.ps1`: build, 29 engine checks with real archives, 28 window checks, pictures. Ends with `CHECK PASS`.
- Engines inside: 7-Zip's `7zr.exe` 26.06 for .7z, and Morpher's ffmpeg for media.
