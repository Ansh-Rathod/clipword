import Defaults
import XCTest
@testable import ClipwordKit

@MainActor
final class AppearanceTests: XCTestCase {
    func testBackgroundOpacityFollowsSettingLive() throws {
        Fixture.resetDefaults()
        Defaults[.paletteOpacity] = 0.6
        let harness = PaletteHarness(container: try Fixture.container())
        defer { harness.window.close() }
        XCTAssertEqual(harness.palette.backdrop.opacity, 0.6, accuracy: 0.001)

        Defaults[.paletteOpacity] = 0.9
        harness.drain(0.05)
        XCTAssertEqual(harness.palette.backdrop.opacity, 0.9, accuracy: 0.001)

        Defaults[.paletteOpacity] = 0
        harness.drain(0.05)
        XCTAssertTrue(harness.palette.backdrop.isHidden, "0% is pure glass")
    }

    func testOpacityIsClamped() {
        let view = PaletteBackdropView()
        view.opacity = 1.7
        XCTAssertEqual(view.opacity, 1)
        view.opacity = -1
        XCTAssertEqual(view.opacity, 0)
    }

    func testPanelIsClippedToRoundedShape() throws {
        Fixture.resetDefaults()
        let harness = PaletteHarness(container: try Fixture.container())
        defer { harness.window.close() }
        let layer = try XCTUnwrap(harness.palette.view.layer)
        XCTAssertTrue(layer.masksToBounds)
        XCTAssertEqual(layer.cornerRadius, Theme.panelRadius)
        XCTAssertEqual(layer.cornerCurve, .continuous)
    }
}
