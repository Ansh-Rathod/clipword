import Defaults
import SwiftData
import XCTest
@testable import ClipwordKit

@MainActor
final class StoreCompatibilityTests: XCTestCase {
    override func setUp() async throws {
        Fixture.resetDefaults()
    }

    func testTestsNeverUseRealLocations() {
        XCTAssertTrue(AppEnvironment.isTestMode)
        XCTAssertNotEqual(AppEnvironment.defaultsSuite, "com.clipword.app")
        XCTAssertFalse(AppSupport.directory.path.contains("Application Support/Clipword"))
        XCTAssertNotEqual(AppEnvironment.pasteboard.name, NSPasteboard.general.name)
        XCTAssertFalse(AppEnvironment.registersGlobalHotkeys)
    }

    /// Data written by a store survives closing and reopening the file with
    /// the app's schema — the same path the user's existing database takes.
    func testStoreRoundTripsOnDisk() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir) }
        let url = dir.appendingPathComponent("Storage.sqlite")

        do {
            let container = try Fixture.container(url: url)
            let store = HistoryStore(modelContext: container.mainContext)
            let items = Fixture.insert(5, into: container.mainContext)
            store.reload()
            store.togglePin(items[3])
            store.toggleBookmark(items[1])
            let folder = store.createFolder(named: "Work")
            store.bookmark(items[2], in: folder)
        }
        let container = try Fixture.container(url: url)
        let store = HistoryStore(modelContext: container.mainContext)
        XCTAssertEqual(store.items.count, 5)
        XCTAssertEqual(store.items.filter(\.isPinned).map(\.plainText), ["Item 3"])
        XCTAssertEqual(Set(store.bookmarks.compactMap(\.plainText)), ["Item 1", "Item 2"])
        XCTAssertEqual(store.folders.map(\.name), ["Work"])
    }

    /// Opens a copy of a real Clipword database (set `CLIPWORD_COMPAT_STORE`
    /// to a `Storage.sqlite` copy) and checks every row is visible.
    func testOpensExistingUserStoreCopy() throws {
        guard let path = ProcessInfo.processInfo.environment["CLIPWORD_COMPAT_STORE"] else {
            throw XCTSkip("CLIPWORD_COMPAT_STORE not set")
        }
        let expected = ProcessInfo.processInfo.environment["CLIPWORD_COMPAT_COUNTS"]?
            .split(separator: ",").compactMap { Int($0) } ?? []
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir) }
        let url = dir.appendingPathComponent("Storage.sqlite")
        try FileManager.default.copyItem(at: URL(fileURLWithPath: path), to: url)

        // Mirror the user's retention so the store doesn't prune on open.
        Defaults[.historyRetention] = .unlimited
        let container = try Fixture.container(url: url)
        let context = container.mainContext
        let history = try context.fetchCount(FetchDescriptor<HistoryItem>())
        let bookmarks = try context.fetchCount(FetchDescriptor<BookmarkItem>())
        let folders = try context.fetchCount(FetchDescriptor<BookmarkFolder>())
        let events = try context.fetchCount(FetchDescriptor<ClipboardEvent>())
        print("compat counts history=\(history) bookmarks=\(bookmarks) folders=\(folders) events=\(events)")
        if expected.count == 4 {
            XCTAssertEqual([history, bookmarks, folders, events], expected)
        }
        XCTAssertGreaterThan(history, 0)

        let store = HistoryStore(modelContext: context)
        store.applyFilters()
        let model = PaletteModel(store: store)
        model.rebuild()
        XCTAssertEqual(model.selectableRows.count, store.items.count)
        model.setSource(.bookmarks)
        model.rebuild()
        XCTAssertFalse(model.isEmpty)
    }
}
