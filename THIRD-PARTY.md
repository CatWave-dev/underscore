# Programs by other people inside Underscore

`Underscore Setup.exe` carries two command-line programs that it did not write. Underscore starts them as separate
programs, unchanged, to do the heavy work. They are not part of Underscore's own code and they keep their own
licences. Neither is stored in this repository.

## FFmpeg

- **Used by:** Morpher, Squeezer and Cutter (video, sound and picture work).
- **What is inside:** `ffmpeg.exe`, version 9.1, the "essentials" 64-bit Windows build from
  [gyan.dev](https://www.gyan.dev/ffmpeg/builds/), unchanged.
- **Licence:** GNU General Public License, version 3. The full text is in
  [third-party/ffmpeg-LICENSE.txt](third-party/ffmpeg-LICENSE.txt), and the installed program keeps a copy next to
  `ffmpeg.exe` (`%LOCALAPPDATA%\Underscore\engines\ffmpeg-9.1\ffmpeg-LICENSE.txt`).
- **Its source code:** <https://github.com/FFmpeg/FFmpeg/commit/74e4393595> (the commit this build was made from),
  and the build itself with its configuration: <https://github.com/GyanD/codexffmpeg/releases/tag/9.1>.
  The exact build options of this ffmpeg build are listed in the `README.txt` inside the gyan.dev package and on
  its release page (linked above).
- FFmpeg is a trademark of Fabrice Bellard. More: <https://ffmpeg.org>.

## 7-Zip (7zr)

- **Used by:** Squeezer (making and opening `.7z` archives).
- **What is inside:** `7zr.exe`, version 26.06, the small standalone console program published by 7-Zip, unchanged.
- **Licence:** GNU Lesser General Public License, with parts under the BSD 3-clause licence. The full text:
  <https://www.7-zip.org/license.txt>.
- **Its source code:** <https://github.com/ip7z/7zip/releases/tag/26.06> and <https://www.7-zip.org/download.html>.
- 7-Zip is copyright (c) Igor Pavlov.

## Putting them in place to build

See "Building it yourself" in [README.md](README.md): the two files go into `morpher\engine\pack\` and
`squeezer\engine\pack\`.
