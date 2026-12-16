import AppKit
import Carbon.HIToolbox
import Defaults
import SwiftData
import XCTest
@testable import ClipwordKit

@MainActor
enum Fixture {
    private static var retained: [ModelContainer] = []

    static func container(url: URL? = nil) throws -> ModelContainer {
        let configuration = url.map { ModelConfiguration(url: $0) }
            ?? ModelConfiguration(isStoredInMemoryOnly: true)
        let container = try ModelContainer(for: AppController.schema, configurations: configuration)
        // Debounced UI work from a finished test may still touch its models;
        // in the app the container lives for the whole process, so do the same.
        retained.append(container)
        return container
    }

    static func resetDefaults() {
        precondition(AppEnvironment.defaultsSuite != "com.clipword.app", "tests must never touch the real defaults suite")
        UserDefaults.clipword.removePersistentDomain(forName: AppEnvironment.defaultsSuite)
        Defaults[.didSetDefaultIgnoredApps] = true
        Defaults[.ignoredApps] = []
        Defaults[.historySize] = 100_000
    }

    static func snapshotData(_ text: String) -> Data {
        let pasteboard = AppEnvironment.pasteboard
        pasteboard.clearContents()
        pasteboard.setString(text, forType: .string)
        return PasteboardSnapshot.capture(from: pasteboard)?.encode() ?? Data()
    }

    /// Inserts `count` text items, newest first, `spacing` seconds apart.
    @discardableResult
    static func insert(
        _ count: Int,
        into context: ModelContext,
        prefix: String = "Item",
        start: Date = .now,
        spacing: TimeInterval = 60,
        pinnedEvery: Int? = nil
    ) -> [HistoryItem] {
        var items: [HistoryItem] = []
        let template = snapshotData("template")
        for index in 0..<count {
            let text = "\(prefix) \(index)"
            let date = start.addingTimeInterval(-Double(index) * spacing)
            let data = count > 200 ? template + Data(text.utf8) : snapshotData(text)
            let item = HistoryItem(
                contentData: data,
                plainText: text,
                applicationBundleId: "com.apple.TextEdit",
                firstCopiedAt: date,
                lastCopiedAt: date,
                isPinned: pinnedEvery.map { index % $0 == 0 } ?? false,
                wordCount: 2,
                lineCount: 1,
                charCount: text.count
            )
            context.insert(item)
            items.append(item)
        }
        try? context.save()
        return items
    }
}

/// Builds and hosts a palette in an off-screen window, like the app does.
@MainActor
final class PaletteHarness {
    let container: ModelContainer
    let store: HistoryStore
    let palette: PaletteViewController
    let window: NSWindow
    var hideCount = 0
    var settingsCount = 0

    init(container: ModelContainer) {
        self.container = container
        store = HistoryStore(modelContext: container.mainContext)
        store.applyFilters()
        palette = PaletteViewController(store: store)
        window = NSWindow(
            contentRect: NSRect(origin: NSPoint(x: -10_000, y: -10_000), size: Theme.paletteSize),
            styleMask: [.borderless],
            backing: .buffered,
            defer: false
        )
        window.isReleasedWhenClosed = false
        window.contentViewController = palette
        window.setContentSize(Theme.paletteSize)
        palette.onHide = { [unowned self] in self.hideCount += 1 }
        palette.onShowSettings = { [unowned self] in self.settingsCount += 1 }
        palette.paletteWillShow()
        palette.focusSearch()
        palette.view.layoutSubtreeIfNeeded()
        drain()
    }

    var selectedText: String? {
        palette.model.selectedEntry?.history?.plainText ?? palette.model.selectedEntry?.bookmark?.plainText
    }

    var selectedPosition: Int? { palette.model.selectedPosition }

    /// Lets queued main-thread work (coalesced rebuilds, searches) run.
    func drain(_ seconds: TimeInterval = 0.02) {
        RunLoop.main.run(until: Date().addingTimeInterval(seconds))
    }

    func type(_ text: String) {
        let editor = palette.searchField.currentEditor() as? NSTextView
        editor?.insertText(text, replacementRange: editor?.selectedRange() ?? NSRange(location: 0, length: 0))
        waitForSearch()
    }

    func waitForSearch(timeout: TimeInterval = 3) {
        var finished = false
        palette.searchDidFinish = { finished = true }
        let deadline = Date().addingTimeInterval(timeout)
        while !finished, Date() < deadline { drain(0.01) }
        palette.searchDidFinish = nil
        drain()
    }

    @discardableResult
    func press(_ keyCode: Int, _ characters: String = "", _ flags: NSEvent.ModifierFlags = []) -> Bool {
        let event = NSEvent.keyEvent(
            with: .keyDown,
            location: .zero,
            modifierFlags: flags,
            timestamp: ProcessInfo.processInfo.systemUptime,
            windowNumber: window.windowNumber,
            context: nil,
            characters: characters,
            charactersIgnoringModifiers: characters,
            isARepeat: false,
            keyCode: UInt16(keyCode)
        )!
        let handled = palette.handleKeyDown(event)
        if !handled {
            // Same path as the real app: an unhandled key goes to the window
            // (and so to the field editor when the search field is focused).
            window.sendEvent(event)
        }
        drain()
        return handled
    }

    func down(_ times: Int = 1) { for _ in 0..<times { press(kVK_DownArrow) } }
    func up(_ times: Int = 1) { for _ in 0..<times { press(kVK_UpArrow) } }
}
