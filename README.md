# underscore_

**Small tools, one place.** Eight little Windows programs with a terminal look, in one setup file.
No account, no internet, no ads, no telemetry.

[![latest version](https://img.shields.io/github/v/release/CatWave-dev/underscore?label=latest&color=5EEAD4)](https://github.com/CatWave-dev/underscore/releases/latest)
[![downloads](https://img.shields.io/github/downloads/CatWave-dev/underscore/total?color=B48CFF)](https://github.com/CatWave-dev/underscore/releases)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-6BA8FF)

https://github.com/user-attachments/assets/c5a669cf-fc5b-401d-ada2-2f233c7c2d8d

<sub>76 seconds: the wheel, the right-click menu, then each tool in use. A staged demo: the tools' windows are real, the desktop around them is made up.</sub>

## Download

**[Underscore Setup.exe](https://github.com/CatWave-dev/underscore/releases/latest/download/Underscore.Setup.exe)** · Windows 10 or 11, 64-bit ·
about 106 MB · English and French · [the download page](https://catwave-dev.github.io/underscore/)

- One file, nothing else needed. It installs into your own user folder: no administrator.
- It is not signed, so Windows shows a blue box the first time: **More info → Run anyway**.
- Run a newer setup file later and it offers `[ UPDATE ]`. `[ uninstall ]` removes everything it made.

<img src="docs/shot-setup.png" width="560" alt="the setup program">

## The tools

| | tool | what it does |
|---|---|---|
| `>_` | **hauler** | copy and move files and folders, each to its own place, fast |
| `%_` | **sizer** | shows what fills a drive, and what looks like junk |
| `~_` | **morpher** | turns any file into another: video, sound, pictures, gifs, subtitles |
| `<_` | **squeezer** | makes files and folders smaller: 7z, zip, or media down to a size |
| `/_` | **cutter** | a simple editor: cut, join and fix video, sound and pictures |
| `#_` | **renamer** | renames many files at once, with an exact preview and undo |
| `?_` | **finder** | finds a file by its name as you type, and proves duplicates |
| `+_` | **caster** | all your screens live in one picture, to share in Discord |

### `>_` hauler: copy and move, fast
Many files at once, a real time estimate, pause and stop. A move keeps the original until its copy is confirmed.

<img src="hauler/docs/shot-running.png" width="820" alt="hauler copying">

### `%_` sizer: what fills the drive
Scans a drive in seconds, draws it as a map, points at what looks like junk. Hands what you tick to Hauler, or
deletes one thing at a time, asked first.

<img src="sizer/docs/shot-scan.png" width="820" alt="sizer after a scan">

### `~_` morpher: turn any file into another
Drop files, pick what they become. Video goes through the graphics card when there is one. A result never
overwrites anything.

<img src="morpher/docs/shot-ready.png" width="820" alt="morpher with nine files">

### `<_` squeezer: make files and folders smaller
Folders into `.7z` or `.zip`, archives back into folders, and video, gifs and pictures down to the size you need
("under 10 MB"). Every archive is checked after it is made.

<img src="squeezer/docs/shot-ready.png" width="820" alt="squeezer with seven lines">

### `/_` cutter: cut, join and fix
Cut, move and join clips, add words and pictures on top, sound underneath. Also crops and resizes pictures.
`SAVE` replaces the original (the old one goes to the Recycle Bin); `SAVE AS` makes a new file.

<img src="cutter/docs/shot-video.png" width="820" alt="cutter with two clips">

### `#_` renamer: rename many files at once
Type the new name once; pieces add a number, the old name, the date or random letters. Every new name is shown
first, nothing is ever replaced, and undo puts the old names back, even after closing.

<img src="renamer/docs/shot-ready.png" width="820" alt="renamer with twelve files">

### `?_` finder: find a file by its name
Reads a drive once, keeps it, then finds as you type. Its duplicates view only calls two files the same after
reading both in full, and always keeps one copy.

<img src="finder/docs/shot-duplicates.png" width="820" alt="finder showing duplicates">

### `+_` caster: all your screens in one picture
Every screen live in one window that you share in Discord: all of them, one, the one your pointer is on, or your
own layout. It plays no sound, records nothing and sends nothing.

<img src="caster/docs/shot-all.png" width="820" alt="caster with four screens">

## Two shortcuts into the tools

<img src="wheel/docs/shot-first.png" width="300" align="right" alt="the wheel">

- **The wheel:** hold `shift` while you drag files in Explorer, and a round menu of what can be done with them
  opens under the pointer.
- **The right-click menu:** right-click files or a folder, then `Underscore`. However many things are selected,
  one window opens with all of them. On Windows 11 it sits under "Show more options".

Both can be switched off in the app's settings.

<br clear="right">

## What it will not do

- It never goes online. There is no network code in any of the tools.
- It never deletes or replaces a file unless you asked for exactly that. Results get a new name instead of
  overwriting.
- It needs no administrator rights and installs nothing system-wide.
- Uninstalling removes the program, its shortcuts and its settings, and nothing it did not make.

## Good to know

It is young. Every tool has its own test suite (run from the built file itself), but it has not been used by many
people yet. If something goes wrong, please open an [issue](https://github.com/CatWave-dev/underscore/issues).

## Building it yourself

You need 64-bit Windows 10 or 11 and the .NET 10 SDK.

1. The two engines are other people's programs and are not in this repository (see
   [THIRD-PARTY.md](THIRD-PARTY.md)). Put them here first:
   - `morpher\engine\pack\ffmpeg.exe` and `morpher\engine\pack\ffmpeg-LICENSE.txt`
   - `squeezer\engine\pack\7zr.exe`
2. `menu\build.ps1` builds the small right-click helper.
3. `tools\check.ps1` builds everything and runs every test (the installer in a sandbox, each window off screen,
   each tool's own suite). It ends with `CHECK PASS` and never touches the real Start menu, desktop or registry.
4. `tools\publish.ps1` makes the one-file `dist\Underscore Setup.exe`.

How it is put together:

- It is one exe with three faces. A file name with "setup" in it is the setup program; `Underscore.exe` is the app;
  `Underscore.exe --tool hauler` is one tool, as its own process with its own taskbar icon.
- Each tool lives in its own folder (`hauler\`, `sizer\`, …) with its source in `src\` and its checks in `tools\`.
  `src\` at the top is the app and the setup program, `wheel\` and `menu\` are the two shortcuts.
- All text goes through `shared\Lang.cs`; English is in the code and French is one table per tool
  ([docs/FRENCH.md](docs/FRENCH.md)).
- The program lives in `%LOCALAPPDATA%\Programs\Underscore`, each tool's settings in
  `%LOCALAPPDATA%\Underscore\data\<tool>\`.

## Licence

Underscore is free to download and use. The source is here to be read; it is not open source:
see [LICENSE](LICENSE). ffmpeg and 7-Zip, which are inside the setup file, keep their own licences:
see [THIRD-PARTY.md](THIRD-PARTY.md).
