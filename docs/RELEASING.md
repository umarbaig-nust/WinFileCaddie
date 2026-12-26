# Releasing FileCaddie

## Before the first release

- [ ] Check the name "FileCaddie" on GitHub, in the Microsoft Store and in trademark records.
- [ ] Apply for free open source code signing, for example at the SignPath Foundation. Until the setup file is signed, Windows SmartScreen warns about it.
- [ ] Watch someone who has never used FileCaddie collect files from three folders and move them without help.

## For every release

1. Set `Version` in `Directory.Build.props` and merge it.
2. Tag that commit, for example `v0.1.0`, and push the tag. The release workflow runs the tests and creates a draft release with the setup file and `SHA256SUMS.txt`.
3. Test the setup file on a clean Windows 10 and a clean Windows 11 machine:
   - [ ] It installs without administrator rights.
   - [ ] *Send to > FileCaddie* adds files, also when FileCaddie was not running.
   - [ ] Copy, move, zip and undo work, also to a second drive.
   - [ ] The window can be used with the keyboard and with Narrator.
   - [ ] Installing over an older version works while FileCaddie is in the tray.
   - [ ] Uninstalling removes the program and the "Send to" entry, and no other files.
4. Publish the draft.
5. Submit the winget package:

   ```powershell
   winget install wingetcreate
   wingetcreate new <address of the setup file in the release>
   ```

   From the second version on, use `wingetcreate update`. The installer type is `inno` and the scope is `user`.
