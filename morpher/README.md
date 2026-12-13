# Morpher

`~_` turn any file into another: video, sound, pictures, gifs, subtitles. Part of the Underscore family; it is inside
`Underscore Setup.exe`, and it can be built on its own (`tools\publish.ps1` -> `dist\Morpher.exe`).

![the window](docs/shot-ready.png)
![the format picker](docs/shot-picker.png)

## Using it
- Drop files or folders anywhere in the window (or `+ files`, `+ folder`, paste with ctrl+v, or type a path).
- Each line has a `-> format` button: click it to choose what that file becomes.
- A bunch at once: the strip above the list has one button per kind ("10 videos -> mp4"): one click sets them all.
  Or select lines like in Explorer (click, ctrl+click, shift+click, ctrl+a) and use any of their buttons.
- The picker shows the formats, then only the options that concern what you picked:
  quality, size, no re-encode if it fits, graphics card (each kind of file keeps its own), and at the bottom a tick
  box **limit the size** for the file(s) you opened the picker for: pick or type a size (click the unit for MB / KB)
  and the result is made to fit under it, with as much quality as that size allows. Off unless you tick it.
- `[ CONVERT ]` (F5). Space pauses, Esc stops. Double-click a line opens the file (the result once there is one),
  `show` points at it in Explorer, Delete takes the selected lines off the list.
- Results go next to each original, or into one folder you choose.

## What it never does
- It never changes, moves or deletes your files. A result never overwrites anything (`name (2).ext`).
- A stopped or failed conversion leaves nothing behind.
- No network.

## Formats
- video -> mp4, mp4 h265, mkv, webm, mov, avi, wmv, mpg, ts, flv, 3gp, ogv, gif, webp moving, or the sound alone
- sound -> mp3, m4a, wav, flac, ogg, opus, wma, aiff, ac3, m4a lossless
- pictures (jpg, png, webp, heic, avif, bmp, tiff, camera raw...) -> jpg, png, webp, bmp, gif, tiff, ico, avif, tga,
  pdf, one pdf for all
- gifs -> mp4, webm, mkv, mov, gif, webp moving, apng, png, jpg
- subtitles -> srt, vtt, ass

Not there yet: pdf into pictures, documents, cutting a video. Compressing files and folders will be its own tool.

## Building and checking
- `tools\check.ps1`: build, real conversions to every format (118 checks), the real window off screen (44 checks),
  pictures in `docs\`. Ends with `CHECK PASS`.
- The engine is ffmpeg 9.1 (GPL v3, gyan.dev build), carried inside the program.
