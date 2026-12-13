# renamer_

Rename many files at once. Part of the Underscore family.

- Drop files or folders in. Choose how the new names are made: keep the name and put something in front or at the
  end, give them all one new name with numbers, random names, dates, replace letters, lower / upper case...
- The list shows every new name before anything happens. Lines that cannot be renamed say why.
- `[ RENAME ]` does it. Nothing is ever replaced. `[ UNDO ]` puts the old names back, even after closing.


## Build and check
```
tools\check.ps1        build, engine test (real files), window test, pictures  ->  CHECK PASS
tools\publish.ps1      the one-file exe in dist\ (normally the hub carries it)
```
`app\Renamer.exe "C:\some file.jpg" "C:\a folder"` opens it with those lines.
