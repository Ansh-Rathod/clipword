import AppKit
import Foundation

/// Process-wide switches read once at launch.
///
/// Production builds use the same on-disk locations as every earlier Clipword
/// build (Flutter host and original Swift app): history in
/// `~/Library/Application Support/Clipword/Storage.sqlite`, preferences in the
/// `com.clipword.app` defaults suite.
///
/// Test runs (`swift test`, or the app launched with `CLIPWORD_TEST_MODE=1`)
/// are sandboxed: they must point at a scratch data directory and defaults
/// suite, write to a private pasteboard instead of the system clipboard, and
/// never synthesize keystrokes into other apps.
enum AppEnvironment {
    private static let env = ProcessInfo.processInfo.environment

    static let isRunningTests: Bool =
        env["XCTestConfigurationFilePath"] != nil
        || env["XCTestBundlePath"] != nil
        || NSClassFromString("XCTestCase") != nil

    static let isTestMode: Bool = isRunningTests || env["CLIPWORD_TEST_MODE"] == "1"

    static var dataDirectory: URL? = {
        if let path = env["CLIPWORD_DATA_DIR"], !path.isEmpty {
            return URL(fileURLWithPath: path, isDirectory: true)
        }
        if isTestMode {
            return FileManager.default.temporaryDirectory
                .appendingPathComponent("ClipwordTests-\(ProcessInfo.processInfo.processIdentifier)", isDirectory: true)
        }
        return nil
    }()

    static let defaultsSuite: String = {
        if let suite = env["CLIPWORD_DEFAULTS_SUITE"], !suite.isEmpty { return suite }
        return isTestMode ? "com.clipword.tests" : "com.clipword.app"
    }()

    /// Global hotkey + paste-stack ⌘V monitor. Off in test mode so a test run
    /// never steals ⇧⌘C from the user's running Clipword.
    static let registersGlobalHotkeys: Bool = !isTestMode && env["CLIPWORD_NO_HOTKEY"] != "1"

    /// Clipboard reads/writes. Test mode uses a private named pasteboard.
    @MainActor static let pasteboard: NSPasteboard =
        isTestMode ? NSPasteboard(name: NSPasteboard.Name("com.clipword.test-pasteboard")) : .general
}
