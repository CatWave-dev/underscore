# ?_ finder

Find a file by its name, instantly. Part of the Underscore family.

- Pick where to look (a drive, a folder, everywhere) or drop a folder on the window.
- Type a part of a name. Words in any order, `.mp4` for an ending, `"two words"` together, `*` and `?` for a
  pattern, `photos\2024` to look in the path.
- Three small filters: kind, size, changed.
- Enter opens it, Ctrl+Enter shows it in its folder, Ctrl+C copies the path, drag it out anywhere, right-click for more.
- A place is read once and kept; the next start finds things at once. "update" (F5) reads it afresh, all of it or
  one drive (the small list beside the button).
- "duplicates": files that are the same to the last byte (proven by their whole content), in groups, biggest waste
  first. Searching never changes anything on disk. The only thing finder can delete is an extra copy of a proven duplicate, on your click, after asking: one copy always stays.
- It only reads the disk. It never changes, moves or deletes anything.

Build and test: `tools\check.ps1` (ends in `CHECK PASS`). One file to share: `tools\publish.ps1` -> `dist\Finder.exe`.
