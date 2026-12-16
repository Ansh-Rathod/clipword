import AppKit
import SwiftUI

/// Hosts `SettingsView` in a standard titled window. While it is open the app
/// shows a Dock icon and menu bar (regular activation policy), like before.
@MainActor
final class SettingsWindowController: NSObject, NSWindowDelegate {
    let model = SettingsModel()
    private var window: NSWindow?
    var onClose: (() -> Void)?

    var isVisible: Bool {
        guard let window else { return false }
        return window.isVisible || window.isMiniaturized
    }

    func show(section: SettingsSection? = nil) {
        if let section { model.section = section }
        model.refresh()
        NSApp.setActivationPolicy(.regular)
        let window = self.window ?? makeWindow()
        self.window = window
        if window.isMiniaturized { window.deminiaturize(nil) }
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
        // Don't start with a control focused: SwiftUI would otherwise focus
        // the shortcut recorder, and the next key press would replace the
        // user's shortcut.
        DispatchQueue.main.async { [weak window] in
            window?.makeFirstResponder(nil)
        }
    }

    /// Brings an open settings window forward. Returns false when closed.
    @discardableResult
    func focusIfOpen() -> Bool {
        guard isVisible else { return false }
        show()
        return true
    }

    private func makeWindow() -> NSWindow {
        let controller = NSHostingController(rootView: SettingsView(model: model))
        let window = NSWindow(
            contentRect: NSRect(origin: .zero, size: Theme.settingsSize),
            styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
            backing: .buffered,
            defer: false
        )
        window.contentViewController = controller
        window.title = "Clipword Settings"
        window.titlebarAppearsTransparent = true
        window.toolbarStyle = .unified
        window.isReleasedWhenClosed = false
        window.isRestorable = false
        window.tabbingMode = .disallowed
        window.minSize = Theme.settingsMinSize
        window.setContentSize(Theme.settingsSize)
        window.delegate = self
        window.center()
        window.setFrameAutosaveName("ClipwordSettings")
        return window
    }

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        sender.orderOut(nil)
        NSApp.setActivationPolicy(.accessory)
        onClose?()
        return false
    }
}
