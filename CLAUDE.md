# Clipword

A clipboard manager. This repo now holds the **native macOS app** (Swift; AppKit + SwiftUI + SwiftData, Liquid Glass). The earlier cross-platform Flutter app (macOS + Windows) was removed on the `native-macos` branch. It is still on `origin/main`, and that is the reference for the Windows version.

## Working on Windows? Read `docs/WINDOWS.md` first

If this session runs on Windows, the task is building the **native Windows version**. `docs/WINDOWS.md` covers the plan, the data that must be kept, where to find the behaviour spec, and how to test. Don't try to build the Swift code on Windows; it is macOS-only.

## Hard rules (both platforms)

- **Never delete, migrate destructively, or "reset" the user's saved data.**
  - macOS: `~/Library/Application Support/Clipword/Storage.sqlite` and the `com.clipword.app` defaults suite.
  - Windows: `%LOCALAPPDATA%\Clipword\Storage.sqlite` and `prefs.json`.
  - New code must open the existing files as they are. If a file can't be opened, ask the user, then move the files into a backup folder; never delete them.
- Test against **copies** of real data, or a scratch data directory. Never test against the live store while the user's app is running.
- Test runs must not share preferences, the clipboard or hotkeys with the user's installed app. Use the test-mode switches: a scratch data dir, a separate prefs location, a private clipboard or none, no global hotkey, and no injected keystrokes. Never let a test build overwrite the app the user is running.
- Screenshots: capture only the app's own window. Never capture the full screen; it shows the user's private content.
- Commit only on a feature branch, never on `main`. End commit messages with the `Co-Authored-By` line the harness asks for.

## macOS app (this branch)

```bash
./run.sh                 # release build → build/Clipword.app, then launch it
scripts/build-app.sh     # build only (CLIPWORD_APP_OUT=/path/X.app to put the bundle elsewhere)
swift test               # 35 tests: store compatibility, list model, keyboard navigation, panel size, performance
```

Requires macOS 26 and Swift 6.2. Layout:

- `Sources/ClipwordKit/Core/`: SwiftData models (the schema must stay identical), HistoryStore, the clipboard monitor, paste, search and ignore rules
- `Sources/ClipwordKit/Palette/`: the palette window
  - `PaletteModel.swift`: the list and selection rules
  - `PaletteViewController.swift`: all keyboard handling
  - `PaletteMenus.swift`: the menus and the When filter
- `Sources/ClipwordKit/Settings/`: the SwiftUI settings window
- `Sources/ClipwordKit/Core/Utilities/AppEnvironment.swift`: test-mode switches (`CLIPWORD_TEST_MODE`, `CLIPWORD_DATA_DIR`, `CLIPWORD_DEFAULTS_SUITE`)
