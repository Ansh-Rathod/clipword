# Windows version: handoff brief

> **Status:** built. The Windows app is in `windows/` on `master`; see the Windows sections of `README.md` and `CLAUDE.md`. This brief is kept as the record of the requirements.

The user is continuing on a Windows PC in a **new chat**, so this file is the whole briefing. Read it fully, check the environment, confirm the plan with the user, then build.

## 1. The goal

Build a **native Windows Clipword** with the same features, buttons, keyboard behaviour and feel as the native macOS app on this branch. It must:

- **keep using the user's existing Windows data** (Section 3) without losing anything
- stay fast: holding an arrow key or scrolling a large history must never lag
- look native to Windows 11: Mica or Acrylic backdrop and Fluent controls are the Windows counterpart of the Mac's Liquid Glass. Include the Mac app's **background opacity slider** too (0 = see-through backdrop, 1 = solid).
- be tested well, especially keyboard navigation (Section 6)

The user asked for this; they didn't ask to keep Flutter. They want a native app on each platform.

## 2. Where things are

| What | Where |
| --- | --- |
| Native macOS app (behaviour spec) | branch `native-macos`, folder `Sources/ClipwordKit/` |
| Old Flutter app incl. the **Windows backend** (reference for Win32 details and data format) | `origin/main` (latest `20eb445`). Run `git show origin/main:<path>`, or check it out in a separate worktree |
| Old Windows backend (Dart) | `origin/main:lib/native/windows/*.dart` (store, prefs, clipboard, monitor, paste, hotkeys, tray, ignore_rules, classifier, link_preview, launch_at_startup, accent, apps, icons, time_filter, search) |
| Old Windows native helper (C++) | `origin/main:windows/runner/clipword_host.cpp` |
| Old Flutter UI (also a spec) | `origin/main:lib/palette/palette_page.dart`, `lib/settings/settings_page.dart`, `lib/app/controller.dart` |

Suggested setup: `git fetch`, then create a branch `native-windows` from `origin/native-macos`. Put the Windows app in a top-level `windows/` folder (e.g. `windows/Clipword.sln`). Don't modify the Swift sources.

## 3. Existing Windows data: must keep working

The Flutter Windows app stored everything in **`%LOCALAPPDATA%\Clipword\`**:

- `Storage.sqlite`: SQLite in WAL mode with foreign keys on. Open it as it is; no destructive migration. You may only add tables or columns.
- `prefs.json`: a flat JSON object of preferences
- `LinkPreviews\`: cached link-preview images

Before writing code, ask the user whether the old Flutter Clipword is still installed or running on this PC. **Back up the folder first**: copy it to `%LOCALAPPDATA%\Clipword-backup-<date>` and tell the user. Develop and test against a **copy**.

### Schema (from `origin/main:lib/native/windows/store.dart`)

Dates are `REAL` **Unix seconds** (milliseconds / 1000). IDs are UUID strings. Booleans are `0`/`1` integers.

```sql
CREATE TABLE history (
  id TEXT PRIMARY KEY, contentData BLOB NOT NULL, plainText TEXT,
  contentType TEXT NOT NULL, category TEXT NOT NULL DEFAULT 'plainText',
  pasteboardTypes BLOB, applicationBundleId TEXT,
  firstCopiedAt REAL NOT NULL, lastCopiedAt REAL NOT NULL,
  copyCount INTEGER NOT NULL DEFAULT 1, pasteCount INTEGER NOT NULL DEFAULT 0,
  lastPastedAt REAL, isPinned INTEGER NOT NULL DEFAULT 0,
  isBookmarked INTEGER NOT NULL DEFAULT 0, wordCount INTEGER NOT NULL DEFAULT 0,
  lineCount INTEGER NOT NULL DEFAULT 0, charCount INTEGER NOT NULL DEFAULT 0,
  readingTimeSeconds INTEGER NOT NULL DEFAULT 0, imageData BLOB, title TEXT);
CREATE TABLE events (
  id TEXT PRIMARY KEY, kind TEXT NOT NULL, occurredAt REAL NOT NULL,
  applicationBundleId TEXT,
  itemId TEXT NOT NULL REFERENCES history(id) ON DELETE CASCADE);
CREATE INDEX events_item ON events(itemId);
CREATE TABLE folders (
  id TEXT PRIMARY KEY, name TEXT NOT NULL, createdAt REAL NOT NULL,
  sortIndex INTEGER NOT NULL DEFAULT 0);
CREATE TABLE bookmarks (
  id TEXT PRIMARY KEY, contentData BLOB NOT NULL, plainText TEXT,
  contentType TEXT NOT NULL, category TEXT NOT NULL DEFAULT 'plainText',
  pasteboardTypes BLOB, applicationBundleId TEXT,
  bookmarkedAt REAL NOT NULL, sourceCopiedAt REAL NOT NULL,
  wordCount INTEGER NOT NULL DEFAULT 0, lineCount INTEGER NOT NULL DEFAULT 0,
  charCount INTEGER NOT NULL DEFAULT 0, readingTimeSeconds INTEGER NOT NULL DEFAULT 0,
  imageData BLOB, title TEXT,
  folderId TEXT REFERENCES folders(id) ON DELETE SET NULL);
CREATE INDEX bookmarks_folder ON bookmarks(folderId);
```

- `events.kind`: `copied` | `pasted`. At most 200 events are kept per item.
- `contentType`: `text` | `rtf` | `html` | `image` | `file`
- `category`: `plainText` | `link` | `code` | `styledText` | `image` | `file` | `color`
- `applicationBundleId` holds the **exe name** on Windows (e.g. `chrome.exe`).
- `contentData` is UTF-8 JSON with **alphabetically sorted keys**. The bytes are compared directly to find duplicates, so encode them deterministically and exactly the same way:
  `{"contentType":"text","fileURLs":[...],"hasColorOnPasteboard":false,"htmlData":"<base64>","imageData":"<base64>","pasteboardTypes":[...],"plainText":"...","rtfData":"<base64>"}`
  Omit keys whose value is null. The canonical code is `origin/main:lib/native/windows/snapshot_codec.dart`.

### prefs.json keys and defaults (from `origin/main:lib/native/windows/prefs.dart`)

`launchAtLogin` false · `pasteAutomatically` true · `pasteWithoutFormatting` false · `searchMode` "mixed" (exact|fuzzy|regex|mixed) · `popupPosition` "center" (cursor|menuBar|center|lastPosition) · `popupLastFrame` "" · `collapsedFolderIDs` [] · `pinPosition` "top" · `saveText`/`saveImages`/`saveFiles` true · `loadLinkPreviews` true · `historySize` 0 (= unlimited) · `historyRetention` "unlimited" (day|week|month|threeMonths|sixMonths|year|unlimited) · `sortOrder` "lastCopied" (lastCopied|firstCopied|copyCount) · `ignoredApps` [1password.exe, keepass.exe, keepassxc.exe, bitwarden.exe] · `allowedAppsOnly` false · `ignoredPasteboardTypes` [ExcludeClipboardContentFromMonitorProcessing, CanIncludeInClipboardHistory, CanUploadToCloudClipboard] · `ignoredRegexPatterns` [] · `clearOnQuit` false · `clearSystemClipboard` false · `didSetDefaultIgnoredApps` · `openShortcut` "Ctrl+Alt+Shift+V" · `windowBackdrop` "mica".

Read unknown keys and keep them when saving the file. Add new ones such as `paletteOpacity` (a double, default 0.6) alongside.

## 4. Recommended stack (confirm with the user)

- **C# on .NET 10 (LTS) + WinUI 3 (Windows App SDK), unpackaged.** WinUI 3 gives native Fluent controls plus a Mica/Acrylic backdrop (`MicaBackdrop` / `DesktopAcrylicBackdrop`). The opacity slider can be a solid layer over the backdrop, as on the Mac.
- Data: `Microsoft.Data.Sqlite`; `System.Text.Json` for `prefs.json`.
- Win32 interop (CsWin32 or P/Invoke):
  - clipboard listener: `AddClipboardFormatListener` / `WM_CLIPBOARDUPDATE`
  - source app: `GetClipboardOwner` → process exe, falling back to the foreground window
  - global hotkey: `RegisterHotKey`
  - paste: restore the previous foreground window, then `SendInput` Ctrl+V
  - tray icon: `Shell_NotifyIcon`
  - launch at login: the HKCU `Run` key, the same mechanism the old `launch_at_startup.dart` used (check it)
- The list must be **virtualized** (`ItemsRepeater` or a virtualizing `ListView`) with fixed row height. Search runs off the UI thread and is cancelled by the next keystroke. Image thumbnails decode off-thread. The detail pane loads after a ~100 ms debounce while the selection moves.
- If the user prefers WPF, or the WinUI setup fails, WPF + .NET 10 with Mica via `DwmSetWindowAttribute` is the fallback.

First check what's installed: `dotnet --list-sdks`, Visual Studio / Build Tools with the "Windows App SDK" / WinUI workload, and `git`. Ask before installing anything big.

## 5. Behaviour spec: copy the macOS app

The Mac sources are the source of truth. Read them on the `native-macos` branch.

- **List model:** `Sources/ClipwordKit/Palette/PaletteModel.swift`
  - Sections are "Pinned" first (hidden while a date filter is on), then day buckets: Today, Yesterday, then "Monday, 14 Dec".
  - Bookmarks view: folders with item counts that can be collapsed (the collapsed state persists in `collapsedFolderIDs`), an "Empty folder" row for an empty folder, and an "Unfiled" section.
  - Selection:
    - the first row is selected automatically, and a new search query selects the top result
    - Recents and Bookmarks each remember their own selection
    - after a delete, the selection stays in the same slot
    - after a pin or reorder, the selection follows the item
    - movement clamps at both ends
- **Keyboard:** `PaletteViewController.handleKeyDown`. Map ⌘ → Ctrl and ⌥ → Alt.
  - ↑/↓, PgUp/PgDn (±8), Home/End
  - Enter: primary action (paste, or copy per the `pasteAutomatically` setting); Ctrl+Enter: the other one; Shift+Enter: without formatting
  - Ctrl+B: Recents ↔ Bookmarks
  - Ctrl+K: actions menu
  - Ctrl+E: edit sheet
  - Alt+B: bookmark; Alt+P: pin
  - Ctrl+Delete / Ctrl+Backspace: delete
  - Ctrl+Shift+V: add to paste stack
  - Ctrl+/: focus search
  - Ctrl+C: copies the selected item, unless search text is selected
  - Ctrl+A/X/V/Z go to the search box
  - Ctrl+,: settings; Ctrl+W: hide
  - Esc chain: close sheet → clear search → clear date filter → hide
  - Typing anywhere goes to the search box. The search box keeps focus while arrows move the selection, which never scrolls out of view.
- **Menus and filters:** `PaletteMenus.swift`
  - item, bookmark and folder context menus
  - Filter menu:
    - When: Any time, Today, Yesterday, This week, Last week, Last 7 days, Last 30 days, This month, Last month, Last 3 months and This year, each with a count badge (greyed out when 0); "Recent Days" (the last 7 days that have clips); and a Custom Range calendar
    - Type, with counts
    - App, with icons and counts
- **Detail pane:** `DetailPaneView.swift`
  - text, image or link-preview card
  - Information: Source app with icon, Content type, Address, Folder, Characters, Words, Copies, Pastes, Bookmarked date
  - an Activity list
- **Footer:** left pill "Bookmarks Ctrl B" / "Recents Ctrl B". Right pill "Paste ↵ · Copy Ctrl ↵ · Actions Ctrl K" (or "Expand/Collapse ↵" when a folder row is selected).
- **Feedback:** toasts (1.4 s) and a short "recently acted" bar on the row.
- **Settings:** `Sources/ClipwordKit/Settings/SettingsView.swift`, with sidebar panes:
  - General: launch at login, open-at position, background opacity, shortcut recorder plus a shortcut reference, search mode, Return-key behaviour, paste without formatting
  - Storage: content types, link previews and cache, history size, retention, sort order, DB size
  - Ignore: Apps / Types / Regex, an allow-list mode, Choose App…
  - Advanced: clear history on quit, clear the system clipboard on quit
- **Panel:**
  - fixed size 720×520, rounded corners, and nothing it shows may ever resize it
  - shown on every virtual desktop, always on top
  - hides on focus loss or Esc, after a paste, or on a click outside
- **Tray:** left click toggles the palette; right click opens a menu with Settings… and Quit.

## 6. Testing (as on the Mac)

Port the spirit of `Tests/ClipwordKitTests/`:

- **Store compatibility:** open a copy of the real `Storage.sqlite` and check that the row counts match `SELECT count(*)` for history, bookmarks, folders and events. Also check that every row decodes, and that the store round-trips after closing and reopening.
- **List model:** sections, pins, day buckets, clamping, page moves, keep-slot on delete, follow on pin, separate selections per view, folders collapsing and the empty-folder row.
- **Keyboard:** drive the real palette view or model with synthesized key input for every shortcut above, and assert that the selected row stays visible.
- **Performance:** with 20,000 items, a rebuild takes < 250 ms, one arrow press < 4 ms, and search < 1.5 s.
- **Panel size:** the panel never changes size while stepping through every row of a real-data copy. This was a real bug on the Mac: large images widened the panel.
- **Test mode:**
  - `CLIPWORD_TEST_MODE=1` plus `CLIPWORD_DATA_DIR=<scratch>`, which also holds prefs.json
  - no global hotkey and no `SendInput`; count simulated pastes instead
  - don't write to the real clipboard during unit tests
  - test builds must not overwrite or share settings with an installed Clipword

## 7. Lessons from the Mac port

- Ask before quarantining or replacing a store that won't open.
- Make sure a debug or test build can't replace the app the user is running.
- Open settings with no control focused; otherwise a stray key changes the shortcut recorder.
- Screenshots: only the app's own windows.
- When done: commit on `native-windows` with a clear message. Update `README.md` (add a Windows section) and the Windows notes in `CLAUDE.md`. Push only when the user asks.
