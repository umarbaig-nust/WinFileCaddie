# Contributing to FileCaddie

Thank you for helping. For anything larger than a small fix, please open an issue first.

## Build and test

You need Windows 10 or 11 and the .NET 10 SDK.

```powershell
dotnet build
dotnet test
dotnet run --project src/FileCaddie.App -- --data-folder=C:\Temp\fc-dev
```

`--data-folder` keeps your real baskets out of the way and runs next to an installed FileCaddie. `--theme=light` and `--theme=dark` override the Windows setting.

`build/build-release.ps1` builds the installer into `artifacts/release`.

## Where things are

| Project | Contains |
| --- | --- |
| `src/FileCaddie.Core` | Transfer engine, zip, baskets, action log. No UI references and no text for users. |
| `src/FileCaddie.App` | WPF window, tray icon, drag-and-drop, "Send to" |
| `tests/FileCaddie.Tests` | Tests for Core, run against temporary folders |

A transfer goes through three steps in Core: `TransferPlanner` lists what would happen without touching the disk, `ConflictResolver` applies the user's choices, and `TransferEngine` carries it out. `BasketRunner` ties them to the database.

## Rules that every change must keep

1. Never overwrite a file unless the user chose "replace".
2. Never delete a source until its copy is verified. A rename on the same drive counts as a safe move.
3. A failure on one file is reported and does not stop the others.
4. Run without administrator rights and make no network calls.
5. Merge through pull requests with a passing build and tests.

A change to the transfer engine needs a test. `FakeOperations` can imitate a second drive, a full disk and other failures.

## Database changes

Never edit a script in `BasketStore.Migrations` that has been released. Append a new one instead.

## Translations

All text is in `src/FileCaddie.App/Resources/Strings.resx`. To add French, copy it to `Strings.fr.resx` and translate the values. An underscore marks the access key of a button; keep these unique within a window.
