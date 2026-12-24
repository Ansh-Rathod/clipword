import Carbon.HIToolbox
import Defaults
import SwiftData
import XCTest
@testable import ClipwordKit

/// Budgets for large histories: the list must stay responsive with tens of
/// thousands of rows and when an arrow key is held down.
@MainActor
final class PerformanceTests: XCTestCase {
    func testLargeHistoryRebuildAndHeldArrowKey() throws {
        Fixture.resetDefaults()
        let container = try Fixture.container()
        Fixture.insert(20_000, into: container.mainContext, spacing: 30)
        let harness = PaletteHarness(container: container)
        defer { harness.window.close() }
        XCTAssertEqual(harness.palette.model.selectableRows.count, 20_000)

        var start = CFAbsoluteTimeGetCurrent()
        harness.palette.model.rebuild()
        let rebuild = CFAbsoluteTimeGetCurrent() - start
        print("rebuild 20k rows: \(Int(rebuild * 1000)) ms")
        XCTAssertLessThan(rebuild, 0.25)

        // Simulates a held arrow key: 600 presses with no detail flush.
        start = CFAbsoluteTimeGetCurrent()
        for _ in 0..<600 {
            let event = NSEvent.keyEvent(
                with: .keyDown, location: .zero, modifierFlags: [], timestamp: 0,
                windowNumber: harness.window.windowNumber, context: nil,
                characters: "", charactersIgnoringModifiers: "", isARepeat: true,
                keyCode: UInt16(kVK_DownArrow)
            )!
            _ = harness.palette.handleKeyDown(event)
            harness.palette.view.layoutSubtreeIfNeeded()
        }
        let perPress = (CFAbsoluteTimeGetCurrent() - start) / 600
        print("arrow press: \(String(format: "%.2f", perPress * 1000)) ms")
        XCTAssertLessThan(perPress, 0.004, "each key press must take well under a frame")
        XCTAssertEqual(harness.selectedPosition, 600)

        harness.press(kVK_End)
        XCTAssertEqual(harness.selectedPosition, 19_999)
        XCTAssertTrue(harness.palette.list.isRowFullyVisible(harness.palette.model.selectedEntryIndex!))

        start = CFAbsoluteTimeGetCurrent()
        harness.type("Item 1999")
        let search = CFAbsoluteTimeGetCurrent() - start
        print("search 20k: \(Int(search * 1000)) ms")
        XCTAssertLessThan(search, 1.5)
        XCTAssertGreaterThan(harness.palette.model.selectableRows.count, 0)
    }
}
