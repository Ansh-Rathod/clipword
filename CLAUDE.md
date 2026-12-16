# Clipword

A clipboard manager with two native apps on `master`:

- `macos/`: the **macOS app** (Swift; AppKit + SwiftUI + SwiftData, Liquid Glass). It is the behaviour spec for both.
- `windows/`: the **Windows app** (C# / .NET 10, WinUI 3, Native AOT), a port of the Mac app.

The earlier cross-platform Flutter app is on the `main` branch (kept for reference: Windows data format, Win32 details). `docs/WINDOWS.md` is the original brief for the Windows port. Don't try to build the Swift code on Windows; it is macOS-only.

## Hard rules (both platforms)

- **Never delete, migrate destructively, or "reset" the user's saved data.**
  - macOS: `~/Library/Application Support/Clipword/Storage.sqlite` and the `com.clipword.app` defaults suite.
  - Windows: `%LOCALAPPDATA%\Clipword\Storage.sqlite` and `prefs.json`.
  - New code must open the existing files as they are. If a file can't be opened, ask the user, then move the files into a backup folder; never delete them.
- Test against **copies** of real data, or a scratch data directory. Never test against the live store while the user's app is running.
- Test runs must not share preferences, the clipboard or hotkeys with the user's installed app. Use the test-mode switches: a scratch data dir, a separate prefs location, a private clipboard or none, no global hotkey, and no injected keystrokes. Never let a test build overwrite the app the user is running.
- Screenshots: capture only the app's own window. Never capture the full screen; it shows the user's private content.
- Commit only on a feature branch, never on `main`. End commit messages with the `Co-Authored-By` line the harness asks for.

## macOS app (`macos/`)

```bash
cd macos
./run.sh                 # release build → build/Clipword.app, then launch it
scripts/build-app.sh     # build only (CLIPWORD_APP_OUT=/path/X.app to put the bundle elsewhere)
swift test               # 35 tests: store compatibility, list model, keyboard navigation, panel size, performance
```

Requires macOS 26 and Swift 6.2. Layout:

- `macos/Sources/ClipwordKit/Core/`: SwiftData models (the schema must stay identical), HistoryStore, the clipboard monitor, paste, search and ignore rules
- `macos/Sources/ClipwordKit/Palette/`: the palette window
  - `PaletteModel.swift`: the list and selection rules
  - `PaletteViewController.swift`: all keyboard handling
  - `PaletteMenus.swift`: the menus and the When filter
- `macos/Sources/ClipwordKit/Settings/`: the SwiftUI settings window
- `macos/Sources/ClipwordKit/Core/Utilities/AppEnvironment.swift`: test-mode switches (`CLIPWORD_TEST_MODE`, `CLIPWORD_DATA_DIR`, `CLIPWORD_DEFAULTS_SUITE`)

## Windows app (`windows/`)

```powershell
cd windows
.\build.ps1                         # Release Native AOT → artifacts\win-x64\Clipword.exe
dotnet test tests\Clipword.Tests    # 34 tests: store compatibility, snapshot encoding, list model, every shortcut, 20k-item performance
.\scripts\stress.ps1 -Count 20000   # real app in test mode on a scratch store: key latency, memory, screenshots of its own window
```

Needs the .NET 10 SDK and the VS "Desktop development with C++" workload (the AOT linker; `build.ps1` puts vswhere on PATH). Layout:

- `src/Clipword.Core/`: everything that isn't WinUI, so tests drive it headless
  - `HistoryStore.cs`: `Storage.sqlite` (Flutter schema, opened as it is; blobs loaded on demand)
  - `Snapshot.cs`: `contentData` JSON, byte-identical to Dart's `jsonEncode`
  - `PaletteModel.cs` / `PaletteController.cs`: ports of the Mac list rules and keyboard handling; `IPaletteView` is the window seen by the controller
  - `Win32/`: clipboard capture/write, message window (clipboard listener, hotkey, tray, single instance), paste, paste-stack hook, launch at login
  - `AppEnvironment.cs`: test-mode switches (`CLIPWORD_TEST_MODE`, `CLIPWORD_DATA_DIR`, `CLIPWORD_E2E`)
- `src/Clipword/`: WinUI 3 app. `AppHost.cs` wires everything (and trims memory when the palette hides), `PaletteWindow` is the 720×520 panel, `SettingsWindow` the settings, `E2EDriver.cs` the in-app stress driver.

Notes:

- The list is a virtualizing `ListView` with fixed 30 px rows; row content is set in `ContainerContentChanging`. Keep per-key work O(1): no full reloads on arrow keys.
- Release builds are Native AOT. Avoid reflection-based JSON and `JsonArray.Add<T>`; check the publish for IL2026/IL3050 warnings and run `stress.ps1` against the AOT build, which also opens every settings page.
- Only the WinUI, DWrite and Runtime parts of the Windows App SDK are referenced; the metapackage adds about 60 MB of AI/ML DLLs.
- WinUI's XAML compiler and activation fail when the checkout path is very long (over ~100 characters before `windows\`). Use a shorter clone path.
