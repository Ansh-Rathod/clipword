import Defaults
import SwiftData
import XCTest
@testable import ClipwordKit

/// The palette must never change size, whatever the detail pane shows.
@MainActor
final class PanelSizeTests: XCTestCase {
    private func assertStableSize(_ harness: PaletteHarness, _ label: String, file: StaticString = #filePath, line: UInt = #line) {
        harness.palette.view.layoutSubtreeIfNeeded()
        XCTAssertEqual(harness.window.frame.size, Theme.paletteSize, "window resized at \(label)", file: file, line: line)
        XCTAssertEqual(harness.palette.view.frame.size, Theme.paletteSize, "content resized at \(label)", file: file, line: line)
    }

    func testLongContentNeverResizesPanel() throws {
        Fixture.resetDefaults()
        let container = try Fixture.container()
        let context = container.mainContext
        let long = String(repeating: "verylongwordwithoutanyspaces", count: 40)
        let samples = [
            long,
            "https://example.com/" + long,
            String(repeating: "line of text that goes on and on ", count: 200),
        ]
        for (index, text) in samples.enumerated() {
            let item = HistoryItem(
                contentData: Fixture.snapshotData(text), plainText: text,
                contentType: .text,
                contentCategory: index == 1 ? .link : .plainText,
                applicationBundleId: "com.example.\(long)", charCount: text.count
            )
            context.insert(item)
        }
        try context.save()
        let harness = PaletteHarness(container: container)
        defer { harness.window.close() }
        assertStableSize(harness, "open")
        for step in 0..<samples.count {
            harness.palette.flushDetail()
            harness.drain(0.1)
            assertStableSize(harness, "row \(step)")
            harness.down()
        }
    }

    /// Walks every clip of a real database copy (`CLIPWORD_COMPAT_STORE`).
    func testRealHistoryNeverResizesPanel() throws {
        guard let path = ProcessInfo.processInfo.environment["CLIPWORD_COMPAT_STORE"] else {
            throw XCTSkip("CLIPWORD_COMPAT_STORE not set")
        }
        Fixture.resetDefaults()
        Defaults[.loadLinkPreviews] = false
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let url = dir.appendingPathComponent("Storage.sqlite")
        try FileManager.default.copyItem(at: URL(fileURLWithPath: path), to: url)
        let harness = PaletteHarness(container: try Fixture.container(url: url))
        defer { harness.window.close() }
        let total = harness.palette.model.selectableRows.count
        for step in 0..<total {
            harness.palette.flushDetail()
            harness.drain(0.03)
            harness.palette.view.layoutSubtreeIfNeeded()
            if harness.window.frame.size != Theme.paletteSize {
                XCTFail("resized to \(harness.window.frame.size) at row \(step): \(harness.selectedText?.prefix(80) ?? "-") type \(harness.palette.model.selectedEntry?.history?.contentTypeRaw ?? "")")
                return
            }
            harness.down()
        }
    }
}
