# Clipword

A native clipboard manager for macOS and Windows. Your history stays on your computer.

- **macOS** (`macos/`): AppKit, SwiftUI and SwiftData, with a Liquid Glass interface. It lives in the menu bar.
- **Windows** (`windows/`): C# / .NET 10 and WinUI 3 with Fluent controls and a Mica or Acrylic backdrop. It lives in the tray. Same features, shortcuts and behaviour as the Mac app.

## Features

- Clipboard history for text, rich text, images, files, links and colors, grouped by day, with pinned items on top
- Open it from anywhere with **⇧⌘C** on macOS or **Ctrl+Alt+Shift+V** on Windows (you can change both), or from the menu bar / tray icon
- Fast search (exact, fuzzy or mixed), plus filters for type, source app and date
- Bookmarks you can sort into folders
- Auto-paste into the app you were using (on macOS this needs the Accessibility permission), paste without formatting, and a paste stack
- Link previews and a detail pane showing the source app, counts and copy/paste activity
- Ignore rules for apps, pasteboard types and regex patterns, or an allow-list mode
- Settings for login, window position, history size and retention, sort order, and clearing on quit

## Keyboard

On Windows, ⌘ is Ctrl and ⌥ is Alt (⌘⌫ is Ctrl+Backspace).

| Key | Action |
| --- | --- |
| ↑ ↓ · PgUp PgDn · Home End | Move through the list |
| ↩ | Paste (or copy, depending on settings) |
| ⌘↩ | The other of paste / copy |
| ⇧↩ | Paste without formatting |
| ⌘C | Copy the selected item (or the selected search text) |
| ⌘B | Switch between Recents and Bookmarks |
| ⌘K | Actions menu |
| ⌘E | Edit the item |
| ⌥B / ⌥P | Bookmark / pin |
| ⌘⌫ | Delete |
| ⇧⌘V | Add to the paste stack |
| ⌘/ | Focus search |
| Esc | Close the sheet, then clear the search, then clear the date filter, then hide |
| ⌘, / ⌘W / ⌘Q | Settings / hide / quit |

Typing anywhere in the palette goes into the search field.

## macOS

Requires macOS 26 or later (for Liquid Glass) and Xcode 26 / Swift 6.2 to build.

```bash
cd macos
./run.sh              # release build → build/Clipword.app, then launch it
./run.sh debug        # debug build
scripts/build-app.sh  # build only
swift test            # unit, navigation and performance tests
```

`swift test` never touches your real data. Tests use a temporary data folder, the `com.clipword.tests` defaults suite and a private pasteboard, and they never inject keystrokes. To check that a copy of a real database opens:

```bash
CLIPWORD_COMPAT_STORE=/path/to/copy/Storage.sqlite swift test --filter StoreCompatibilityTests
```

Data:

- History: `~/Library/Application Support/Clipword/Storage.sqlite` (SwiftData)
- Preferences: the `com.clipword.app` defaults suite

## Windows

Requires Windows 10 version 2004 or later (Windows 11 for Mica and rounded corners). To build: the .NET 10 SDK, plus Visual Studio 2022 or later (or Build Tools) with the "Desktop development with C++" workload, which the Native AOT linker needs.

```powershell
cd windows
.\build.ps1                      # Release, Native AOT → artifacts\win-x64\Clipword.exe
.\build.ps1 -Rid win-arm64       # ARM64
.\build.ps1 -Test                # run the unit tests first
dotnet test tests\Clipword.Tests # unit, keyboard, store compatibility and performance tests
.\scripts\stress.ps1 -Count 20000 # seed a scratch store and drive the real palette (see below)
```

The app is unpackaged and self-contained: copy `artifacts\win-x64` anywhere and run `Clipword.exe`. A second launch shows the running palette. `--background` starts it in the tray (launch at login uses this).

Memory: while the palette is hidden, Clipword hands its memory back to Windows, so it sits at about 3 MB of working set in the tray. While open it uses what WinUI needs to draw, and only about 30 rows are ever created however long the history is.

Data:

- History: `%LOCALAPPDATA%\Clipword\Storage.sqlite` (the same schema as the earlier Flutter build)
- Preferences: `%LOCALAPPDATA%\Clipword\prefs.json` (unknown keys are kept)

### Testing on Windows

Tests never touch your real data or the installed app. `dotnet test` uses throwaway folders, an in-memory clipboard and no hotkeys. `scripts\stress.ps1` runs the real app in test mode:

| Variable | Effect |
| --- | --- |
| `CLIPWORD_TEST_MODE=1` | private in-memory clipboard, no clipboard listener, no global hotkey, no injected keystrokes, its own single-instance lock |
| `CLIPWORD_DATA_DIR=<dir>` | store, prefs and log in `<dir>` instead of `%LOCALAPPDATA%\Clipword` (required by `--seed`) |
| `CLIPWORD_E2E=<file>` | drive the palette through its keyboard paths and write timings, memory and a screenshot of the app's own window next to `<file>`, then quit |

`Clipword.exe --seed N --exit` fills the scratch store with N clips.

## Your data

Both apps use the same locations and schema that earlier Clipword builds used, so existing history, bookmarks, folders and settings carry over. If the database ever can't be opened, Clipword asks before doing anything, and it moves the files into a backup folder instead of deleting them.

## Layout

```
macos/Sources/Clipword/             entry point
macos/Sources/ClipwordKit/App/      app lifecycle, status item, hotkeys, menus
macos/Sources/ClipwordKit/Core/     models, store, clipboard monitor, paste, search
macos/Sources/ClipwordKit/Palette/  the palette window (AppKit + Liquid Glass)
macos/Sources/ClipwordKit/Settings/ settings window (SwiftUI)
macos/Tests/ClipwordKitTests/       tests

windows/src/Clipword.Core/          store, prefs, search, list model, keyboard controller, Win32 clipboard / hotkey / tray / paste
windows/src/Clipword/               WinUI 3 app: palette window, menus, settings window
windows/tests/Clipword.Tests/       tests
windows/scripts/stress.ps1          end-to-end stress run against a scratch store
```
