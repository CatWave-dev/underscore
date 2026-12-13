# underscore_

**Small tools, one place.** Eight small Windows tools with a terminal look, in one setup file.
No account, no ads, no tracking. It never goes online.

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
- Run a newer setup file later and it offers `[ UPDATE ]`.
- The file is made as `Underscore Setup.exe`. GitHub replaces the space with a dot, so a browser download arrives as
  `Underscore.Setup.exe`. It is the same file.

<img src="docs/shot-setup.png" width="560" alt="the setup program">

## What it will not do

- It never goes online. Nothing in the tools can connect to the internet.
- It never deletes or replaces a file unless you asked for exactly that. Three tools can, and only on your click:
  - `cutter`: `SAVE` replaces the original. The old one goes to the Recycle Bin, or stays next to it as
    `name (old)` when the Recycle Bin cannot take it. `SAVE AS` makes a new file instead.
  - `sizer` and `finder` delete only what you pick, after asking: to the Recycle Bin, or for good if you press that
    button instead. `finder` only deletes extra copies of a proven duplicate: one copy always stays.
  - `hauler`, when you choose "move", removes an original only after its copy is confirmed. If a file is already at the
    destination, you choose what happens: skip, newer wins, replace, or keep both. Each start is "skip" (or "keep
    both" if that was your last choice).
- `morpher` and `squeezer` never write over a file that is already there: a result gets a name like `name (2)`.
  `renamer` never replaces a file either.
- It needs no administrator rights and writes only inside your own Windows account.
- Uninstalling takes back what setup and the app made (the lists below say what). Your own files, and what the tools
  made for you, stay.

## Check it yourself

### Check your download

The fingerprint (SHA-256) of version 0.10.0 is:

```
6f26d59f4d45eca6e09ba48d56fd1580aee5a07b5f8253e9938c0af30f2d066b
```

To compare it, open PowerShell in the folder where you saved the file and run:

```
Get-FileHash .\Underscore.Setup.exe
```

The long code it prints in the `Hash` column must be the same. If it is not, do not run the file.

The same file was put through [VirusTotal](https://www.virustotal.com/gui/file/6f26d59f4d45eca6e09ba48d56fd1580aee5a07b5f8253e9938c0af30f2d066b/detection) on 13 December 2026: of 63 antivirus engines, 62 find nothing,
including Microsoft, Kaspersky, ESET and Bitdefender. One small engine, Zillya, reports a generic guess
("Trojan.Generic"), as often happens with a new unsigned program. The numbers can change when engines look again.

The setup file is not made by an automatic public build. It is built on the author's own PC with `tools\publish.ps1`,
because the two engines inside it (ffmpeg and 7zr) are not in this repository, so a public build service would not
have everything it needs. The fingerprint helps you spot a damaged or swapped download. It cannot prove who made the
file: it is published in the same place as the file.

### What setup changes on your PC

Everything below was read from the source (`src\Installer.cs`, the tools, `wheel\src` and `menu\Stub.cs`). It is all
for the current Windows user. The program asks Windows for no more rights than you already have, so there is no
administrator prompt. Nothing is written under `HKEY_LOCAL_MACHINE` (the machine-wide part of the registry), in
`Program Files` or in `ProgramData`.

**Files and folders**

- **The program folder:** `%LOCALAPPDATA%\Programs\Underscore`. It holds `Underscore.exe` (the app and all eight tools),
  `UnderscoreMenu.exe` (the small helper for the right-click menu) and an `icons` folder.
- **The data folder:** `%LOCALAPPDATA%\Underscore`. It holds:
  - `data\<tool>\`: each tool's settings and logs. The wheel keeps a short error log and a `hold` folder there, where
    the results of its quick actions wait until you drag them out. The wheel empties `hold` when it starts.
  - `engines\`: the two engines (ffmpeg and 7zr). They are unpacked the first time a tool needs them, and checked
    against a known SHA-256 before use.
  - `language.txt`: your language choice, one word.
  - small marker files that exist only when you changed that setting: `wheel.off`, `wheel.nostart`, `menu.off`,
    `fullmenu.on`.
  - `menu-log.txt`: only written if the right-click helper could not open something.
- **Start menu shortcuts:** an `Underscore` folder in your own Start menu, with one shortcut for the app and, unless you
  untick it in setup, one per tool.
- **Desktop shortcuts:** only the ones you tick in setup. A shortcut is removed again only if it starts Underscore's
  own file; a file with the same name that is not Underscore's is left alone.
- **Temporary files:** while they work, the tools and the right-click helper put short-lived files in Windows' temp
  folder (names starting with `cutter-`, `morpher-`, `squeezer-` or `underscore-menu-`). They are meant to be removed
  when the job ends. Uninstalling does not go through the temp folder.

**Registry (current user only, `HKEY_CURRENT_USER`)**

- **The list of installed apps:** `Software\Microsoft\Windows\CurrentVersion\Uninstall\Underscore`. It holds the name,
  version, folder, icon and the command that uninstalls.
- **Start with Windows (the wheel):** one value, `Underscore Wheel`, in `Software\Microsoft\Windows\CurrentVersion\Run`.
  It is there only while the wheel is on and set to start with Windows. Underscore never writes in `...\Explorer\StartupApproved\Run`
  (that is where Task Manager keeps its own on/off choice); it only removes its own note there when you turn the wheel on
  in settings, and when you uninstall.
- **The right-click menu:** three keys called `Underscore`, under `Software\Classes\*\shell`,
  `Software\Classes\Directory\shell` and `Software\Classes\Directory\Background\shell`. Only while the menu is on.
- **The Windows 11 "full menu" setting (optional):** only if you tick it in settings. It adds the key
  `Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32` with an empty default value. This
  setting belongs to Windows and changes every right-click menu, not only Underscore's. Underscore notes what it added
  (in `fullmenu.on`), and takes back only that; if the setting was already there before, it is left in place.
  It shows after you sign out of Windows and in again.

**What is on after a first install**

After a first install the wheel is on (and starts with Windows) and so is the right-click menu. Both can be switched
off in the app's settings, and the choice stays after an update.

**What uninstall takes back**

Uninstall closes the wheel, then removes: the shortcuts Underscore made; the three right-click keys; the `Run` value
and its note in `StartupApproved`; the "full menu" setting if Underscore set it; the entry in the list of installed
apps; the whole data folder; and the program folder. When uninstall is run from the installed program (the usual way),
that folder cannot be deleted while the program is still open, so a hidden command prompt waits (it checks once a
second, for a day at most) and removes the folder once the program has closed. The `Underscore` Start menu folder is removed if it is empty. Temporary files in the temp folder and
anything the tools made for you are not touched.

### How the wheel and the right-click menu work

**The wheel** is `Underscore.exe --wheel`, a background process with an icon near the clock. About 30 times a second it
asks Windows whether the mouse button that drags and the `shift` key are down, and where the pointer is. When `shift`
is pressed during a drag that started in an Explorer window, it opens its round menu. It uses no hook and puts nothing
into other programs. It does not see what you type: the only keys it reads are `shift`, and `esc` while the wheel is
open. The files you drag are dropped onto the wheel like on any window. Its quick actions only read your originals:
convert, shrink and pack make their results in a folder of their own, "copy to" copies into the folder it names, and
the other slices open a tool with your files.

**The right-click menu** is a set of registry lines (listed above). Each line starts `UnderscoreMenu.exe`, a small
helper that has no network code and only starts `Underscore.exe` from its own folder. When you select many files,
Explorer starts one helper per file, all at once. The helpers pass their paths to each other through a private channel
that only your Windows account can open. The first one gathers them, then opens one tool with every path. It writes the
paths to a small list in the temp folder first, so that a crash does not lose them quietly. On a very busy PC a file can
rarely end up in a second window.

### How it was tested

Every tool has its own checks in `<tool>\tools\check.ps1`, and `tools\check.ps1` at the top runs the setup, the app,
the wheel, the right-click helper and then every tool's own checks. They are scripts that build the program and then
run it in its own test modes, on real files and folders made in a throw-away folder. For example, the renamer checks
rename real files and folders, put the old names back, and try name clashes and odd names. The hub checks install,
update and uninstall on a pretend PC (a folder with its own temporary registry key). The window tests drive the real
windows off screen, once in English and once in French. Morpher, squeezer and cutter use real conversions, archives and
renders. Each script ends with one line, `CHECK PASS` or `CHECK FAIL`, and also checks that nothing is left running.
They were written by the author and Claude: they are not an outside audit.

## The tools

| | tool | what it does |
|---|---|---|
| `>_` | **hauler** | copies and moves files and folders, fast |
| `%_` | **sizer** | shows what fills a drive, and what looks like junk |
| `~_` | **morpher** | turns any file into another: video, sound, pictures, gifs, subtitles |
| `<_` | **squeezer** | makes files and folders smaller: 7z, zip, or video and pictures down to a size you pick |
| `/_` | **cutter** | a simple editor: cut, join and fix video, sound and pictures |
| `#_` | **renamer** | renames many files at once, with an exact preview and undo |
| `?_` | **finder** | finds files by name as you type, and spots true duplicates |
| `+_` | **caster** | all your screens live in one picture, to share in Discord |

### `>_` hauler: copy and move, fast
Many files at once, a real time estimate, pause and stop. A move keeps the original until its copy is confirmed.

<img src="hauler/docs/shot-running.png" width="820" alt="hauler copying">

### `%_` sizer: what fills the drive
Scans a drive in seconds, draws it as a map, points at what looks like junk. Hands what you tick to hauler, or
deletes one thing at a time, after asking.

<img src="sizer/docs/shot-scan.png" width="820" alt="sizer after a scan">

### `~_` morpher: turn any file into another
Drop files, pick what they become. Video goes through the graphics card when there is one. A result never
replaces anything.

<img src="morpher/docs/shot-ready.png" width="820" alt="morpher with nine files">

### `<_` squeezer: make files and folders smaller
Folders into `.7z` or `.zip`, archives back into folders, and video, gifs and pictures down to the size you need
("under 10 MB"). Every archive is checked after it is made.

<img src="docs/clip-squeeze.gif" width="640" alt="a 200 MB clip made to fit under 10 MB, in ten seconds">

<img src="squeezer/docs/shot-ready.png" width="820" alt="squeezer with seven lines">

### `/_` cutter: cut, join and fix
Cut, move and join clips, add words and pictures on top, sound underneath. Also crops and resizes pictures.
`SAVE` replaces the original (the old one goes to the Recycle Bin, or stays next to it as `(old)`); `SAVE AS` makes
a new file.

<img src="cutter/docs/shot-video.png" width="820" alt="cutter with two clips">

### `#_` renamer: rename many files at once
Type the new name once; pieces add a number, the old name, the date or random letters. Every new name is shown
first, nothing is ever replaced, and undo puts the old names back, even after closing.

<img src="renamer/docs/shot-ready.png" width="820" alt="renamer with twelve files">

### `?_` finder: find a file by its name
Reads a drive once, keeps it, then finds as you type. Its duplicates view calls files a proven duplicate only after
reading them in full, and you can delete extra copies there, after asking: one copy of each file always stays.

<img src="finder/docs/shot-duplicates.png" width="820" alt="finder showing duplicates">

### `+_` caster: all your screens in one picture
Every screen live in one window that you share in Discord: all of them, one, the one your pointer is on, or your
own layout. It plays no sound, records nothing and sends nothing.

<img src="caster/docs/shot-all.png" width="820" alt="caster with four screens">

## Two shortcuts into the tools

- **The wheel:** hold `shift` while you drag files in Explorer, and a round menu of actions opens under the pointer.
- **The right-click menu:** right-click files or a folder, then `Underscore`. However many things are selected,
  one window opens with all of them. On Windows 11 it sits under "Show more options"; the settings have an optional
  switch that brings Windows' full menu back at once.

Both are on after setup, and both can be switched off in the app's settings.

<img src="docs/clip-wheel.gif" width="640" alt="three pictures dragged with shift: the wheel opens, 'smaller', '10 MB or less', done">

## Good to know

It is young. Every tool is tested (see above), but not many people have used it yet. If something goes wrong,
please open an [issue](https://github.com/CatWave-dev/underscore/issues). To report a security problem, see
[SECURITY.md](SECURITY.md). What changed between versions is in [CHANGELOG.md](CHANGELOG.md).

It is made by one hobbyist, together with Claude, an AI assistant made by Anthropic.

## Building it yourself

You need 64-bit Windows 10 or 11 and the .NET 10 SDK.

1. The two engines are other people's programs and are not in this repository (see
   [THIRD-PARTY.md](THIRD-PARTY.md)). Put them here first:
   - `morpher\engine\pack\ffmpeg.exe` and `morpher\engine\pack\ffmpeg-LICENSE.txt`
   - `squeezer\engine\pack\7zr.exe`
2. `menu\build.ps1` builds the small right-click helper.
3. `tools\check.ps1` builds everything and runs every test (the installer in a sandbox, each window off screen,
   each tool's own suite). It ends with `CHECK PASS`. It works in throw-away folders and in a temporary registry key
   (`HKEY_CURRENT_USER\Software\UnderscoreSelfTest`) that it removes at the end; it does not touch your real Start menu
   or desktop. It also redraws the pictures in the `docs` folders.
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
