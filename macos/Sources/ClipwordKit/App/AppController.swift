import AppKit
import Defaults
import KeyboardShortcuts
import SwiftData
import UniformTypeIdentifiers

/// Wires the store, clipboard monitor, palette, settings, status item and
/// global hotkeys together. One instance per process.
@MainActor
public final class AppController: NSObject {
    let container: ModelContainer
    let store: HistoryStore
    let palette: PaletteViewController
    let paletteWindow: PaletteWindowController
    let settings = SettingsWindowController()
    private let monitor = ClipboardMonitor()
    private var statusItem: NSStatusItem?
    private var pasteStackMonitor: Any?
    private var observations: [Defaults.Observation] = []
    private var lastStatusClick = Date.distantPast

    init(container: ModelContainer) {
        self.container = container
        store = HistoryStore(modelContext: container.mainContext)
        palette = PaletteViewController(store: store)
        paletteWindow = PaletteWindowController(palette: palette)
        super.init()
        store.applyFilters()

        palette.onShowSettings = { [weak self] in self?.showSettings() }
        palette.onQuit = { [weak self] in self?.quit() }
        palette.onOpenURL = { url in NSWorkspace.shared.open(url) }
        paletteWindow.isSettingsVisible = { [weak self] in self?.settings.isVisible ?? false }

        settings.model.databaseSizeProvider = { [weak self] in self?.store.databaseSize ?? "—" }
        settings.model.onPickIgnoredApps = { [weak self] in self?.pickIgnoredApps() }
        settings.model.onShortcutChanged = { Self.persistOpenShortcut() }

        monitor.onNewCopy = { [weak self] pasteboard in
            self?.store.addFromPasteboard(pasteboard)
        }
    }

    // MARK: Launch

    func start() {
        seedDefaultIgnoredApps()
        // The setting is shared with earlier Clipword builds, but the login
        // item belongs to each app bundle: register this one if it's on.
        if Defaults[.launchAtLogin], !AppEnvironment.isTestMode, !LaunchAtLoginHelper.isEnabled {
            LaunchAtLoginHelper.setEnabled(true)
        }
        installMainMenu()
        installStatusItem()
        observePreferences()
        monitor.start()
        if AppEnvironment.registersGlobalHotkeys {
            registerHotkey()
            registerPasteStackMonitor()
        }
    }

    private func seedDefaultIgnoredApps() {
        guard !Defaults[.didSetDefaultIgnoredApps] else { return }
        var apps = Defaults[.ignoredApps]
        for bundleId in Defaults.Keys.defaultIgnoredAppBundleIDs where !apps.contains(bundleId) {
            apps.append(bundleId)
        }
        Defaults[.ignoredApps] = apps
        Defaults[.didSetDefaultIgnoredApps] = true
    }

    // MARK: Store

    static let schema = Schema([
        HistoryItem.self,
        ClipboardEvent.self,
        WordFrequency.self,
        DailyStats.self,
        BookmarkItem.self,
        BookmarkFolder.self,
    ])

    /// Opens the existing history database in place. The schema is identical
    /// to every earlier Clipword build, so the user's store opens without a
    /// migration. If it ever can't be opened, nothing is deleted: the user
    /// chooses between quitting (store untouched) and moving it aside into a
    /// timestamped backup folder before starting fresh.
    static func openContainer() -> ModelContainer? {
        try? FileManager.default.createDirectory(at: AppSupport.directory, withIntermediateDirectories: true)
        let configuration = ModelConfiguration(url: AppSupport.storeURL)
        do {
            return try ModelContainer(for: schema, configurations: configuration)
        } catch {
            NSLog("Clipword: could not open store at \(AppSupport.storeURL.path): \(error)")
            if !AppEnvironment.isTestMode {
                let alert = NSAlert()
                alert.alertStyle = .critical
                alert.messageText = "Clipword couldn’t open its history database"
                alert.informativeText = "\(error.localizedDescription)\n\nYour existing history has not been changed. You can quit and try again, or move the database into a backup folder and start with an empty history."
                alert.addButton(withTitle: "Quit")
                alert.addButton(withTitle: "Back Up & Start Fresh")
                NSApp.activate(ignoringOtherApps: true)
                guard alert.runModal() == .alertSecondButtonReturn else { return nil }
            }
            quarantineStore()
            return try? ModelContainer(for: schema, configurations: configuration)
        }
    }

    private static func quarantineStore() {
        let fm = FileManager.default
        let stamp = ISO8601DateFormatter().string(from: Date()).replacingOccurrences(of: ":", with: "-")
        let backup = AppSupport.directory.appendingPathComponent("StoreBackup-\(stamp)", isDirectory: true)
        try? fm.createDirectory(at: backup, withIntermediateDirectories: true)
        for name in ["Storage.sqlite", "Storage.sqlite-wal", "Storage.sqlite-shm", ".Storage_SUPPORT"] {
            let source = AppSupport.directory.appendingPathComponent(name)
            guard fm.fileExists(atPath: source.path) else { continue }
            try? fm.moveItem(at: source, to: backup.appendingPathComponent(name))
        }
    }

    // MARK: Palette & settings

    func togglePalette(fromStatusItem: Bool = false) {
        if settings.focusIfOpen() { return }
        paletteWindow.toggle(fromStatusItem: fromStatusItem)
    }

    func showSettings(section: SettingsSection? = nil) {
        paletteWindow.hide()
        settings.show(section: section)
    }

    func quit() {
        if Defaults[.clearOnQuit] {
            store.clear(unpinnedOnly: false)
        }
        if Defaults[.clearSystemClipboard] {
            AppEnvironment.pasteboard.clearContents()
        }
        NSApp.terminate(nil)
    }

    // MARK: Hotkeys

    /// The open shortcut lives in the shared `com.clipword.app` suite (so it
    /// survives moving between builds); KeyboardShortcuts reads the process'
    /// standard defaults, so mirror it in at launch and back out on change.
    private static let shortcutKey = "KeyboardShortcuts_openClipword"

    private func registerHotkey() {
        if let stored = UserDefaults.clipword.object(forKey: Self.shortcutKey) {
            UserDefaults.standard.set(stored, forKey: Self.shortcutKey)
        }
        if KeyboardShortcuts.getShortcut(for: .openClipword) == nil {
            KeyboardShortcuts.setShortcut(.init(.c, modifiers: [.command, .shift]), for: .openClipword)
            Self.persistOpenShortcut()
        }
        KeyboardShortcuts.onKeyUp(for: .openClipword) { [weak self] in
            self?.togglePalette()
        }
    }

    static func persistOpenShortcut() {
        if let value = UserDefaults.standard.object(forKey: shortcutKey) {
            UserDefaults.clipword.set(value, forKey: shortcutKey)
        } else {
            UserDefaults.clipword.removeObject(forKey: shortcutKey)
        }
    }

    /// Paste stack: each ⌘V in another app pastes the next stacked clip.
    private func registerPasteStackMonitor() {
        guard PasteService.isAccessibilityTrusted else { return }
        pasteStackMonitor = NSEvent.addGlobalMonitorForEvents(matching: .keyDown) { [weak self] event in
            guard event.modifierFlags.intersection([.command, .option, .control]) == [.command],
                  event.charactersIgnoringModifiers?.lowercased() == "v" else { return }
            Task { @MainActor in
                guard let self, let item = self.store.popPasteStack() else { return }
                self.store.select(item, paste: true)
            }
        }
    }

    // MARK: Preferences side effects

    private func observePreferences() {
        observations = [
            Defaults.observe(.launchAtLogin, options: []) { change in
                Task { @MainActor in LaunchAtLoginHelper.setEnabled(change.newValue) }
            },
            Defaults.observe(.historySize, options: []) { [weak self] _ in
                Task { @MainActor in
                    self?.store.prune()
                    self?.store.reload()
                    self?.refreshSettings()
                }
            },
            Defaults.observe(.historyRetention, options: []) { [weak self] _ in
                Task { @MainActor in
                    self?.store.pruneByRetention()
                    self?.store.reload()
                    self?.refreshSettings()
                }
            },
            Defaults.observe(.sortOrder, options: []) { [weak self] _ in
                Task { @MainActor in self?.store.reload() }
            },
            Defaults.observe(.searchMode, options: []) { [weak self] _ in
                Task { @MainActor in self?.palette.scheduleSearch() }
            },
            Defaults.observe(.pasteAutomatically, options: []) { [weak self] _ in
                Task { @MainActor in self?.palette.refreshChrome() }
            },
        ]
    }

    private func refreshSettings() {
        settings.model.refresh()
    }

    private func pickIgnoredApps() {
        let panel = NSOpenPanel()
        panel.title = "Choose App to Ignore"
        panel.message = "Clipword will ignore clipboard content copied from the selected app(s)."
        panel.prompt = "Add"
        panel.allowedContentTypes = [.application]
        panel.allowsMultipleSelection = true
        panel.canChooseDirectories = false
        panel.directoryURL = URL(fileURLWithPath: "/Applications")
        guard panel.runModal() == .OK else { return }
        var apps = Defaults[.ignoredApps]
        for url in panel.urls {
            guard let bundleId = Bundle(url: url)?.bundleIdentifier, !apps.contains(bundleId) else { continue }
            apps.append(bundleId)
        }
        Defaults[.ignoredApps] = apps
    }

    // MARK: Status item

    private func installStatusItem() {
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        if let button = item.button {
            button.image = NSImage(systemSymbolName: "doc.on.clipboard", accessibilityDescription: "Clipword")
            button.image?.isTemplate = true
            button.target = self
            button.action = #selector(statusItemClicked(_:))
            button.sendAction(on: [.leftMouseUp, .rightMouseUp])
            button.toolTip = "Clipword"
        }
        statusItem = item
        paletteWindow.statusButton = item.button
    }

    @objc private func statusItemClicked(_ sender: Any?) {
        let event = NSApp.currentEvent
        if event?.type == .rightMouseUp || event?.modifierFlags.contains(.control) == true {
            showStatusMenu()
            return
        }
        guard Date().timeIntervalSince(lastStatusClick) > 0.3 else { return }
        lastStatusClick = Date()
        togglePalette(fromStatusItem: true)
    }

    private func showStatusMenu() {
        guard let item = statusItem else { return }
        let menu = NSMenu()
        menu.autoenablesItems = false
        menu.add("Open Clipword", symbol: "doc.on.clipboard") { [weak self] in
            self?.togglePalette(fromStatusItem: true)
        }
        menu.add("Settings…", key: ",", modifiers: .command, symbol: "gear") { [weak self] in
            self?.showSettings()
        }
        menu.addSeparator()
        menu.add("Quit Clipword", key: "q", modifiers: .command) { [weak self] in
            self?.quit()
        }
        item.menu = menu
        item.button?.performClick(nil)
        item.menu = nil
    }

    // MARK: Main menu

    /// Needed for standard text editing shortcuts (⌘X/⌘C/⌘V/⌘Z/⌘A) in text
    /// fields; visible only while Settings is open.
    private func installMainMenu() {
        let main = NSMenu()

        let appItem = NSMenuItem()
        let appMenu = NSMenu(title: "Clipword")
        appMenu.add("About Clipword") { NSApp.orderFrontStandardAboutPanel(nil) }
        appMenu.addSeparator()
        appMenu.add("Settings…", key: ",", modifiers: .command) { [weak self] in self?.showSettings() }
        appMenu.addSeparator()
        appMenu.addItem(withTitle: "Hide Clipword", action: #selector(NSApplication.hide(_:)), keyEquivalent: "h")
        appMenu.add("Quit Clipword", key: "q", modifiers: .command) { [weak self] in self?.quit() }
        appItem.submenu = appMenu
        main.addItem(appItem)

        let editItem = NSMenuItem()
        let edit = NSMenu(title: "Edit")
        edit.addItem(withTitle: "Undo", action: Selector(("undo:")), keyEquivalent: "z")
        let redo = edit.addItem(withTitle: "Redo", action: Selector(("redo:")), keyEquivalent: "z")
        redo.keyEquivalentModifierMask = [.command, .shift]
        edit.addItem(.separator())
        edit.addItem(withTitle: "Cut", action: #selector(NSText.cut(_:)), keyEquivalent: "x")
        edit.addItem(withTitle: "Copy", action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        edit.addItem(withTitle: "Paste", action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        edit.addItem(withTitle: "Select All", action: #selector(NSText.selectAll(_:)), keyEquivalent: "a")
        editItem.submenu = edit
        main.addItem(editItem)

        let windowItem = NSMenuItem()
        let windowMenu = NSMenu(title: "Window")
        windowMenu.addItem(withTitle: "Close", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        windowMenu.addItem(withTitle: "Minimize", action: #selector(NSWindow.performMiniaturize(_:)), keyEquivalent: "m")
        windowItem.submenu = windowMenu
        main.addItem(windowItem)
        NSApp.windowsMenu = windowMenu

        NSApp.mainMenu = main
    }
}
