# Cutter

`/_` cut, join and fix: video, sound, pictures. The simple editor of the Underscore family; it is inside
`Underscore Setup.exe`, and it can be built on its own (`tools\publish.ps1` -> `dist\Cutter.exe`).

![a film](docs/shot-video.png)
![a picture and words on top](docs/shot-top.png)
![a picture](docs/shot-picture.png)
![a sound](docs/shot-sound.png)

## Using it
- Drop a file in the window (or `open`, or ctrl + v for a screenshot). One picture opens the picture editor;
  anything else opens as a film on a timeline. Drop more files to join them.
- **Cut**: drag the ends of a clip. `split` cuts it in two at the playhead; click a piece and `remove` it.
- **Move**: drag a clip along the timeline. Its ends hold on to what they come near; where there is no clip the
  film is black. Dragged past its neighbour, it changes places with it.
- **Reframe**: pick the shape of the film (16:9, 9:16, 1:1, 4:5), then `crop` to choose the part that stays.
  `turn`, `mirror`.
- **`+ add`**: another clip, a picture on top, words on top, a sound under. What lies on top is placed and sized
  in the picture itself, has its own time in the lane above the film, and can travel across the picture.
- **This clip**: `speed`, `sound`, `fades`, `looks` (black and white, vintage, cinema...), `effects` (blur, grain,
  dark edges, pixels, a slow move closer).
- **Pictures**: crop (free or a shape), turn, mirror, `size...`, `looks and light...`, `copy`. Left / right go to
  the picture before / after in the same folder.
- **Timeline**: ctrl + wheel makes it longer or shorter (never higher); the wheel alone moves along it.
- `keys` in the header lists every shortcut.

## Saving
- `[ SAVE ]` puts the edited version in the place of the original; the old one goes to the Recycle Bin. The first
  time it only says so: press it again.
- `save as` makes a new file and leaves the original as it is. A film can be saved as MP4 or as a GIF; a gif
  that was opened stays a gif.
- `fast cut` (shown for a plain cut): no re-encode, instant, no quality lost; starts on the key picture just before
  the cut.

## What it never does
- It never destroys the version it replaces (Recycle Bin), and replaces nothing if that cannot be done.
- A stopped or failed save leaves nothing behind. No network.

## Building and checking
- `tools\check.ps1`: build + every test, last line `CHECK PASS`.
- `tools\publish.ps1`: one-file `dist\Cutter.exe`.
