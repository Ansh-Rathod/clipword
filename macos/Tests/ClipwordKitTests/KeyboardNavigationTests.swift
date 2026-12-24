import AppKit
import Carbon.HIToolbox
import Defaults
import SwiftData
import XCTest
@testable import ClipwordKit

/// Drives the real palette view controller with synthesized key events, the
/// same way the panel's local event monitor does in the app.
@MainActor
final class KeyboardNavigationTests: XCTestCase {
    var harness: PaletteHarness!

    override func setUp() async throws {
        Fixture.resetDefaults()
        Defaults[.pasteAutomatically] = true
        let container = try Fixture.container()
        Fixture.insert(30, into: container.mainContext)
        harness = PaletteHarness(container: container)
    }

    override func tearDown() async throws {
        harness?.window.close()
        harness = nil
    }

    func testArrowsPageHomeEnd() {
        XCTAssertEqual(harness.selectedText, "Item 0")
        harness.down()
        XCTAssertEqual(harness.selectedText, "Item 1")
        harness.down(3)
        XCTAssertEqual(harness.selectedText, "Item 4")
        harness.up()
        XCTAssertEqual(harness.selectedText, "Item 3")
        harness.press(kVK_PageDown)
        XCTAssertEqual(harness.selectedText, "Item 11")
        harness.press(kVK_PageUp)
        XCTAssertEqual(harness.selectedText, "Item 3")
        harness.press(kVK_End)
        XCTAssertEqual(harness.selectedText, "Item 29")
        harness.down()
        XCTAssertEqual(harness.selectedText, "Item 29")
        harness.press(kVK_Home)
        XCTAssertEqual(harness.selectedText, "Item 0")
        harness.up()
        XCTAssertEqual(harness.selectedText, "Item 0")
    }

    func testSelectedRowStaysVisibleWhileNavigating() {
        for step in 1...29 {
            harness.down()
            let row = harness.palette.model.selectedEntryIndex!
            XCTAssertTrue(harness.palette.list.isRowFullyVisible(row), "row hidden after \(step) presses")
        }
        for _ in 0..<29 {
            harness.up()
            XCTAssertTrue(harness.palette.list.isRowFullyVisible(harness.palette.model.selectedEntryIndex!))
        }
    }

    func testSearchFieldKeepsFocusWhileNavigating() {
        harness.down(2)
        XCTAssertNotNil(harness.palette.searchField.currentEditor())
        XCTAssertTrue(harness.palette.model.listFocused)
        harness.press(kVK_ANSI_X, "x")
        XCTAssertEqual(harness.palette.searchField.stringValue, "x")
    }

    func testTypingFiltersAndSelectsTopResult() {
        harness.down(5)
        harness.type("Item 2")
        harness.waitForSearch()
        let results = harness.palette.model.selectableRows.compactMap { harness.palette.model.entries[$0].history?.plainText }
        XCTAssertTrue(results.allSatisfy { $0.contains("2") }, "\(results)")
        XCTAssertEqual(harness.selectedPosition, 0)
        harness.down()
        XCTAssertEqual(harness.selectedPosition, 1)
    }

    func testEscapeChainClearsSearchThenTimeFilterThenHides() {
        harness.type("Item 1")
        harness.palette.applyFilters(time: .today)
        harness.drain()
        harness.press(kVK_Escape)
        XCTAssertEqual(harness.palette.searchField.stringValue, "")
        XCTAssertEqual(harness.hideCount, 0)
        harness.press(kVK_Escape)
        XCTAssertFalse(harness.store.timeFilter.isActive)
        XCTAssertEqual(harness.hideCount, 0)
        harness.press(kVK_Escape)
        XCTAssertEqual(harness.hideCount, 1)
    }

    func testReturnPastesSelectionAndHides() {
        harness.down(2)
        let before = PasteService.simulatedPasteCount
        harness.press(kVK_Return)
        harness.drain(0.15)
        XCTAssertEqual(harness.hideCount, 1)
        XCTAssertEqual(AppEnvironment.pasteboard.string(forType: .string), "Item 2")
        XCTAssertEqual(PasteService.simulatedPasteCount, before + 1)
    }

    func testCommandReturnCopiesWithoutPasting() {
        harness.down()
        let before = PasteService.simulatedPasteCount
        harness.press(kVK_Return, "\r", .command)
        XCTAssertEqual(AppEnvironment.pasteboard.string(forType: .string), "Item 1")
        XCTAssertEqual(PasteService.simulatedPasteCount, before)
    }

    func testCommandCCopiesSelectedItem() {
        harness.down(4)
        harness.press(kVK_ANSI_C, "c", .command)
        XCTAssertEqual(AppEnvironment.pasteboard.string(forType: .string), "Item 4")
    }

    func testDeleteShortcutRemovesAndKeepsSlot() {
        harness.down(3)
        harness.press(kVK_Delete, "\u{8}", .command)
        harness.drain(0.05)
        XCTAssertEqual(harness.store.items.count, 29)
        XCTAssertFalse(harness.store.items.contains { $0.plainText == "Item 3" })
        XCTAssertEqual(harness.selectedText, "Item 4")
    }

    func testOptionPPinsAndSelectionFollows() {
        harness.down(5)
        harness.press(kVK_ANSI_P, "p", .option)
        harness.drain(0.05)
        XCTAssertTrue(harness.store.items.first { $0.plainText == "Item 5" }!.isPinned)
        XCTAssertEqual(harness.selectedText, "Item 5")
        XCTAssertEqual(harness.palette.model.entries.first?.title, "Pinned")
    }

    func testBookmarkAndSwitchSources() {
        harness.down(1)
        harness.press(kVK_ANSI_B, "b", .option)
        harness.down(1)
        harness.press(kVK_ANSI_B, "b", .option)
        harness.drain(0.05)
        XCTAssertEqual(harness.store.bookmarks.count, 2)

        harness.press(kVK_ANSI_B, "b", .command)
        XCTAssertEqual(harness.palette.model.source, .bookmarks)
        XCTAssertNotNil(harness.palette.model.selectedEntry?.bookmark)
        harness.down()
        let bookmarkSelection = harness.selectedText

        harness.press(kVK_ANSI_B, "b", .command)
        XCTAssertEqual(harness.palette.model.source, .history)
        XCTAssertEqual(harness.selectedText, "Item 2", "history selection restored")
        harness.press(kVK_ANSI_B, "b", .command)
        XCTAssertEqual(harness.selectedText, bookmarkSelection, "bookmark selection restored")
    }

    func testEditSheetCapturesKeysAndSaves() {
        harness.down(2)
        harness.press(kVK_ANSI_E, "e", .command)
        XCTAssertNotNil(harness.palette.sheet)
        // Arrows belong to the sheet now, not the list.
        harness.down()
        XCTAssertEqual(harness.selectedText, "Item 2")
        if let editor = harness.window.firstResponder as? NSTextView {
            editor.selectAll(nil)
            editor.insertText("Edited text", replacementRange: editor.selectedRange())
        }
        harness.press(kVK_Return, "\r", .command)
        harness.drain(0.05)
        XCTAssertNil(harness.palette.sheet)
        XCTAssertTrue(harness.store.items.contains { $0.plainText == "Edited text" })
    }

    func testEscapeClosesSheetBeforeAnythingElse() {
        harness.press(kVK_ANSI_E, "e", .command)
        XCTAssertNotNil(harness.palette.sheet)
        harness.press(kVK_Escape)
        XCTAssertNil(harness.palette.sheet)
        XCTAssertEqual(harness.hideCount, 0)
    }

    func testCommandWHidesAndCommaOpensSettings() {
        harness.press(kVK_ANSI_W, "w", .command)
        XCTAssertEqual(harness.hideCount, 1)
        harness.press(kVK_ANSI_Comma, ",", .command)
        XCTAssertEqual(harness.settingsCount, 1)
    }

    func testPasteStack() {
        harness.down()
        harness.press(kVK_ANSI_V, "v", [.command, .shift])
        harness.down()
        harness.press(kVK_ANSI_V, "v", [.command, .shift])
        XCTAssertEqual(harness.store.pasteStack.map(\.plainText), ["Item 1", "Item 2"])
    }

    func testDetailPaneFollowsSelectionAfterDebounce() {
        harness.down(3)
        harness.palette.flushDetail()
        XCTAssertEqual(harness.palette.detail.displayedText, "Item 3")
    }
}
