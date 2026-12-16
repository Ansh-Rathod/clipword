import Defaults
import SwiftData
import XCTest
@testable import ClipwordKit

@MainActor
final class PaletteModelTests: XCTestCase {
    var container: ModelContainer!
    var store: HistoryStore!
    var model: PaletteModel!

    override func setUp() async throws {
        Fixture.resetDefaults()
        container = try Fixture.container()
    }

    private func build(_ count: Int, spacing: TimeInterval = 60, pinnedEvery: Int? = nil) {
        Fixture.insert(count, into: container.mainContext, spacing: spacing, pinnedEvery: pinnedEvery)
        store = HistoryStore(modelContext: container.mainContext)
        store.applyFilters()
        model = PaletteModel(store: store)
        model.rebuild()
    }

    private var selectedText: String? { model.selectedEntry?.history?.plainText ?? model.selectedEntry?.bookmark?.plainText }

    func testSelectsFirstRowAndClampsAtEdges() {
        build(5)
        XCTAssertEqual(selectedText, "Item 0")
        model.move(by: -1)
        XCTAssertEqual(selectedText, "Item 0")
        model.move(by: 3)
        XCTAssertEqual(selectedText, "Item 3")
        model.move(by: 8)
        XCTAssertEqual(selectedText, "Item 4")
        model.moveToStart()
        XCTAssertEqual(selectedText, "Item 0")
        model.moveToEnd()
        XCTAssertEqual(selectedText, "Item 4")
        XCTAssertTrue(model.listFocused)
    }

    func testPinnedSectionComesFirstAndSectionsAreNotSelectable() {
        build(6, pinnedEvery: 3) // Items 0 and 3 pinned
        XCTAssertEqual(model.entries.first?.kind, .section)
        XCTAssertEqual(model.entries.first?.title, "Pinned")
        let order = model.selectableRows.compactMap { model.entries[$0].history?.plainText }
        XCTAssertEqual(Array(order.prefix(2)), ["Item 0", "Item 3"])
        XCTAssertEqual(order.count, 6)
        for row in model.selectableRows {
            XCTAssertNotEqual(model.entries[row].kind, .section)
        }
    }

    func testDaySectionsSplitByDay() {
        build(4, spacing: 86_400 * 1.5)
        let sections = model.entries.filter { $0.kind == .section }.map(\.title)
        XCTAssertEqual(sections.count, 4)
        XCTAssertEqual(sections.first, "Today")
    }

    func testDeleteKeepsSelectionInSameSlot() {
        build(5)
        model.move(by: 2)
        let doomed = model.selectedEntry!.history!
        model.mutate { store.delete(doomed) }
        XCTAssertEqual(selectedText, "Item 3")
        model.moveToEnd()
        let last = model.selectedEntry!.history!
        model.mutate { store.delete(last) }
        XCTAssertEqual(selectedText, "Item 3", "deleting the last row selects the new last row")
    }

    func testSelectionFollowsItemWhenListReorders() {
        build(5)
        model.move(by: 2)
        let item = model.selectedEntry!.history!
        store.togglePin(item)
        model.rebuild(policy: .follow)
        XCTAssertEqual(selectedText, "Item 2")
        XCTAssertEqual(model.selectedPosition, 0)
    }

    func testPerSourceSelectionIsRemembered() {
        build(6)
        for item in store.items.prefix(3) { store.toggleBookmark(item) }
        model.rebuild()
        model.move(by: 4)
        XCTAssertEqual(selectedText, "Item 4")
        model.setSource(.bookmarks)
        model.rebuild()
        XCTAssertNotNil(model.selectedEntry?.bookmark)
        model.move(by: 1)
        let bookmarkSelection = selectedText
        model.setSource(.history)
        model.rebuild()
        XCTAssertEqual(selectedText, "Item 4")
        model.setSource(.bookmarks)
        model.rebuild()
        XCTAssertEqual(selectedText, bookmarkSelection)
    }

    func testFoldersCollapseAndShowEmptyRows() {
        build(4)
        let work = store.createFolder(named: "Work")
        _ = store.createFolder(named: "Empty")
        store.bookmark(store.items[0], in: work)
        store.bookmark(store.items[1], in: work)
        store.toggleBookmark(store.items[2])
        model.setSource(.bookmarks)
        model.rebuild()

        let kinds = model.entries.map(\.kind)
        XCTAssertTrue(kinds.contains(.folder))
        XCTAssertTrue(kinds.contains(.emptyFolder))
        XCTAssertEqual(model.entries.filter { $0.kind == .bookmark }.count, 3)
        XCTAssertTrue(model.entries.contains { $0.kind == .section && $0.title == "Unfiled" })

        model.toggleFolder(work.id)
        model.rebuild()
        XCTAssertEqual(model.entries.filter { $0.kind == .bookmark }.count, 1)
        XCTAssertTrue(Defaults[.collapsedFolderIDs].contains(work.id.uuidString))
        model.toggleFolder(work.id)
        model.rebuild()
        XCTAssertEqual(model.entries.filter { $0.kind == .bookmark }.count, 3)
    }

    func testTimeFilterHidesPinnedSection() {
        build(5, pinnedEvery: 2)
        store.timeFilter = .today
        store.applyFilters()
        model.rebuild()
        XCTAssertFalse(model.entries.contains { $0.title == "Pinned" })
    }
}
