# FileCaddie

Collect files from many folders into named baskets, then copy, move or zip a whole basket in one step.

FileCaddie is free, open source (MIT) and runs on 64-bit Windows 10 and 11. It needs no administrator rights and never connects to the internet.

## Use it

1. **Collect.** Drag files and folders from Explorer into the window, or right-click them and choose *Send to > FileCaddie*. The basket only remembers where they are; nothing is moved yet.
2. **Choose what to do.** Click *Copy to*, *Move to* or *Zip*.
3. **Settle name conflicts.** If a name is already taken, you choose per file: keep both, skip, or replace.

Changed your mind after a move? *Undo last move* puts the files back.

Closing the window keeps FileCaddie in the taskbar corner, so *Send to* stays quick. Right-click the icon to exit.

### Keyboard

| Key | Action |
| --- | --- |
| Ctrl+N, F2, Delete | New, rename or delete a basket (Delete works in the basket list) |
| Ctrl+O, Ctrl+Shift+O | Add files, add folders |
| Ctrl+V | Add the files you copied in Explorer |
| Delete | Take the selected items out of the basket |
| F5 | Check again which files are missing or changed |

## How your files are kept safe

- An existing file is only overwritten if you choose *Replace* for it.
- Every copy is compared with its original (SHA-256) before it appears under its own name.
- When moving to another drive, the original is deleted only after that check. On the same drive, the file is simply renamed.
- If one file fails, the others continue, and you get a list of what failed and why.
- You can cancel at any time without losing a file or leaving half a file behind. The same goes for a crash: FileCaddie cleans up the next time it starts.

Good to know:

- Links inside folders (symbolic links and junctions) are skipped, not followed.
- *Undo* leaves a file where it is if you changed it after the move or if its old place is taken. It cannot bring back a file that you chose to replace.
- When two files in one basket have the same name, *Replace* is not offered between them, because one would be lost.

## Install

Download the setup file from the Releases page. To check the download, compare its SHA-256 with `SHA256SUMS.txt`:

```powershell
Get-FileHash .\FileCaddie-0.1.0-setup.exe
```

Uninstalling removes the program and its *Send to* entry. Your files are not touched. The list of your baskets stays in `%LOCALAPPDATA%\FileCaddie`; delete that folder if you no longer want it.

## Contribute

See [CONTRIBUTING.md](CONTRIBUTING.md). FileCaddie is available under the [MIT license](LICENSE).
