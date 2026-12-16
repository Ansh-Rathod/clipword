# Clipword

A native clipboard manager for macOS, built with AppKit, SwiftUI and SwiftData, with a Liquid Glass interface. It lives in the menu bar, and your history stays on this Mac.

## Features

- Clipboard history for text, rich text, images, files, links and colors, grouped by day, with pinned items on top
- Open it from anywhere with **⇧⌘C** (you can change this), or from the menu bar icon
- Fast search (exact, fuzzy or mixed), plus filters for type, source app and date
- Bookmarks you can sort into folders
- Auto-paste into the app you were using (needs the Accessibility permission), paste without formatting, and a paste stack
- Link previews and a detail pane showing the source app, counts and copy/paste activity
- Ignore rules for apps, pasteboard types and regex patterns, or an allow-list mode
- Settings for login, window position, history size and retention, sort order, and clearing on quit

## Keyboard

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

## Requirements

- macOS 26 or later (needed for Liquid Glass)
- Xcode 26 / Swift 6.2 to build

## Build and run

```bash
./run.sh              # release build → build/Clipword.app, then launch it
./run.sh debug        # debug build
scripts/build-app.sh  # build only
swift test            # unit, navigation and performance tests
```

`swift test` never touches your real data. Tests use a temporary data folder, the `com.clipword.tests` defaults suite and a private pasteboard, and they never inject keystrokes. To check that a copy of a real database opens:

```bash
CLIPWORD_COMPAT_STORE=/path/to/copy/Storage.sqlite swift test --filter StoreCompatibilityTests
```

## Data

- History: `~/Library/Application Support/Clipword/Storage.sqlite` (SwiftData)
- Preferences: the `com.clipword.app` defaults suite

These are the same locations and schema that earlier Clipword builds used, so your existing history, bookmarks, folders and settings carry over. If the database ever can't be opened, Clipword asks before doing anything, and it moves the files into a backup folder instead of deleting them.

## Layout

```
Sources/Clipword/            entry point
Sources/ClipwordKit/App/     app lifecycle, status item, hotkeys, menus
Sources/ClipwordKit/Core/    models, store, clipboard monitor, paste, search
Sources/ClipwordKit/Palette/ the palette window (AppKit + Liquid Glass)
Sources/ClipwordKit/Settings/ settings window (SwiftUI)
Tests/ClipwordKitTests/      tests
```
