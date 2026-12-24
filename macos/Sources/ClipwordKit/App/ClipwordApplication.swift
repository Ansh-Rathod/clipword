import AppKit

/// App entry used by the `Clipword` executable.
public enum ClipwordApplication {
    @MainActor
    public static func run() {
        let app = NSApplication.shared
        let delegate = AppDelegate()
        app.delegate = delegate
        app.setActivationPolicy(.accessory)
        withExtendedLifetime(delegate) {
            app.run()
        }
    }
}

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    private(set) var controller: AppController?

    func applicationDidFinishLaunching(_ notification: Notification) {
        guard let container = AppController.openContainer() else {
            NSApp.terminate(nil)
            return
        }
        let controller = AppController(container: container)
        self.controller = controller
        controller.start()
        // Test-mode launch hooks used for end-to-end checks of the built app.
        if AppEnvironment.isTestMode {
            let env = ProcessInfo.processInfo.environment
            if env["CLIPWORD_SHOW_SETTINGS"] == "1" {
                controller.showSettings(section: env["CLIPWORD_SETTINGS_SECTION"].flatMap(SettingsSection.init(rawValue:)))
            } else if env["CLIPWORD_SHOW_PALETTE"] == "1" {
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.3) { controller.togglePalette() }
                if let keys = env["CLIPWORD_E2E_KEYS"] {
                    E2EDriver.run(keys: keys, palette: controller.palette)
                }
            }
        }
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { false }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        controller?.togglePalette()
        return false
    }

    func applicationSupportsSecureRestorableState(_ app: NSApplication) -> Bool { true }
}
