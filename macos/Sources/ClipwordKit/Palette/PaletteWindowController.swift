import AppKit
import Defaults

/// Borderless floating panel that can become key (borderless windows can't by
/// default) so the search field receives typing.
final class PalettePanel: NSPanel {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }
}

/// Shows, positions and hides the palette panel. Mirrors the Flutter host's
/// rules: toggled by the hotkey / status item, hidden on Esc, ⌘W, paste,
/// focus loss or a click outside, and placed per Settings → Open at.
@MainActor
final class PaletteWindowController: NSObject, NSWindowDelegate {
    let panel: PalettePanel
    let palette: PaletteViewController
    weak var statusButton: NSStatusBarButton?

    private var keyMonitor: Any?
    private var outsideClickMonitor: Any?
    private var resignObserver: NSObjectProtocol?
    private(set) var isShown = false
    private var lastToggle = Date.distantPast
    private var shownAt = Date.distantPast
    private var suppressFocusLossUntil = Date.distantPast
    private var showGeneration = 0
    /// While true (settings open, menus tracking…) focus loss doesn't hide.
    var isSettingsVisible: () -> Bool = { false }
    var onShow: (() -> Void)?

    init(palette: PaletteViewController) {
        self.palette = palette
        panel = PalettePanel(
            contentRect: NSRect(origin: .zero, size: Theme.paletteSize),
            styleMask: [.borderless],
            backing: .buffered,
            defer: false
        )
        super.init()
        panel.isReleasedWhenClosed = false
        panel.isRestorable = false
        panel.hidesOnDeactivate = false
        panel.animationBehavior = .utilityWindow
        panel.level = .floating
        panel.isFloatingPanel = true
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient]
        panel.backgroundColor = .clear
        panel.isOpaque = false
        panel.hasShadow = true
        panel.isMovableByWindowBackground = true
        panel.title = "Clipword"
        panel.setAccessibilityTitle("Clipword")
        panel.contentViewController = palette
        panel.setContentSize(Theme.paletteSize)
        // The palette is a fixed size. Lock it so no content (a large image,
        // a long unbreakable string) can ever grow the panel through Auto Layout.
        panel.contentMinSize = Theme.paletteSize
        panel.contentMaxSize = Theme.paletteSize
        NSLayoutConstraint.activate([
            palette.view.widthAnchor.constraint(equalToConstant: Theme.paletteSize.width),
            palette.view.heightAnchor.constraint(equalToConstant: Theme.paletteSize.height),
        ])
        panel.delegate = self

        palette.onHide = { [weak self] in self?.hide() }
        palette.onOpenShortcut = { [weak self] in
            guard let self, Date().timeIntervalSince(self.shownAt) > 0.45 else { return }
            self.hide()
        }

        keyMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            guard let self, self.isShown, event.window === self.panel else { return event }
            return self.palette.handleKeyDown(event) ? nil : event
        }
        outsideClickMonitor = NSEvent.addGlobalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown]) { [weak self] _ in
            Task { @MainActor in
                guard let self, self.isShown else { return }
                if self.isClickInStatusItem() { return }
                self.hideBecauseFocusLeft()
            }
        }
        resignObserver = NotificationCenter.default.addObserver(
            forName: NSApplication.didResignActiveNotification,
            object: nil,
            queue: .main
        ) { [weak self] _ in
            Task { @MainActor in self?.hideBecauseFocusLeft() }
        }
    }

    var isVisible: Bool { isShown && panel.isVisible }

    func toggle(source: PaletteSource? = nil, fromStatusItem: Bool = false) {
        if isVisible {
            if let source, source != palette.model.source {
                palette.setSource(source)
                return
            }
            guard Date().timeIntervalSince(lastToggle) > 0.3 else { return }
            lastToggle = Date()
            hide()
            return
        }
        lastToggle = Date()
        show(source: source, fromStatusItem: fromStatusItem)
    }

    func show(source: PaletteSource? = nil, fromStatusItem: Bool = false, activate: Bool = true) {
        PasteSession.captureFrontmost()
        onShow?()
        if let source { palette.setSource(source) }
        showGeneration += 1
        let generation = showGeneration
        isShown = true
        shownAt = Date()
        suppressFocusLossUntil = Date().addingTimeInterval(0.6)
        position(fromStatusItem: fromStatusItem)
        palette.paletteWillShow()
        present(activate: activate)
        // Activation can lag behind ordering on a cold hotkey press; retry
        // once so the search field reliably ends up with the caret.
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.15) { [weak self] in
            guard let self, self.isShown, self.showGeneration == generation, activate else { return }
            if !self.panel.isKeyWindow || !NSApp.isActive {
                self.present(activate: true)
            }
        }
    }

    private func present(activate: Bool) {
        panel.orderFrontRegardless()
        // The shadow is computed from the window's alpha. Recompute it once the
        // rounded content has drawn, so it never keeps a stale outline.
        panel.contentView?.layoutSubtreeIfNeeded()
        panel.display()
        panel.invalidateShadow()
        if activate {
            NSApp.activate(ignoringOtherApps: true)
            panel.makeKeyAndOrderFront(nil)
        }
        palette.focusSearch()
    }

    func hide() {
        guard isShown else { return }
        showGeneration += 1
        isShown = false
        panel.makeFirstResponder(nil)
        panel.orderOut(nil)
        palette.paletteDidHide()
    }

    private func hideBecauseFocusLeft() {
        guard isShown, Date() > suppressFocusLossUntil else { return }
        if isSettingsVisible() { return }
        if panel.attachedSheet != nil { return }
        hide()
    }

    func windowDidResignKey(_ notification: Notification) {
        guard isShown, !NSApp.isActive else { return }
        hideBecauseFocusLeft()
    }

    func windowDidMove(_ notification: Notification) {
        guard isShown else { return }
        Defaults[.popupLastFrame] = NSStringFromRect(panel.frame)
    }

    // MARK: Placement

    private func isClickInStatusItem() -> Bool {
        guard let button = statusButton, let window = button.window else { return false }
        let rect = window.convertToScreen(button.convert(button.bounds, to: nil))
        return NSMouseInRect(NSEvent.mouseLocation, rect, false)
    }

    private func position(fromStatusItem: Bool) {
        let size = Theme.paletteSize
        let placement = Defaults[.popupPosition]
        let preferStatusItem = placement == .menuBar || (fromStatusItem && placement == .lastPosition)
        let screen = screenForPlacement(preferStatusItem: preferStatusItem)
        let visible = screen.visibleFrame
        let frame: NSRect
        switch placement {
        case .cursor:
            let mouse = NSEvent.mouseLocation
            let x = min(max(mouse.x - size.width / 2, visible.minX + 8), visible.maxX - size.width - 8)
            let y = min(max(mouse.y - size.height - 20, visible.minY + 8), visible.maxY - size.height - 8)
            frame = NSRect(x: x, y: y, width: size.width, height: size.height)
        case .menuBar:
            frame = frameNearStatusItem(size: size) ?? NSRect(
                x: visible.maxX - size.width - 20,
                y: visible.maxY - size.height - 12,
                width: size.width,
                height: size.height
            )
        case .lastPosition:
            let stored = NSRectFromString(Defaults[.popupLastFrame])
            // Ignore a saved frame on a display that is no longer attached.
            if stored.width > 0, NSScreen.screens.contains(where: { $0.visibleFrame.intersects(stored) }) {
                let target = NSScreen.screens.first { $0.visibleFrame.intersects(stored) }?.visibleFrame ?? visible
                frame = clamp(stored, size: size, to: target)
            } else {
                frame = centered(size: size, on: visible)
            }
        case .center:
            frame = centered(size: size, on: visible)
        }
        panel.setFrame(frame, display: false, animate: false)
    }

    private func screenForPlacement(preferStatusItem: Bool) -> NSScreen {
        if preferStatusItem, let screen = statusButton?.window?.screen {
            return screen
        }
        let mouse = NSEvent.mouseLocation
        return NSScreen.screens.first { NSMouseInRect(mouse, $0.frame, false) }
            ?? NSScreen.main
            ?? NSScreen.screens[0]
    }

    private func frameNearStatusItem(size: NSSize) -> NSRect? {
        guard let button = statusButton, let window = button.window else { return nil }
        let rect = window.convertToScreen(button.convert(button.bounds, to: nil))
        let visible = (window.screen ?? NSScreen.main)?.visibleFrame ?? .zero
        let x = min(max(rect.midX - size.width / 2, visible.minX + 8), visible.maxX - size.width - 8)
        var y = rect.minY - size.height - 8
        if y < visible.minY { y = rect.maxY + 8 }
        return NSRect(x: x, y: y, width: size.width, height: size.height)
    }

    private func centered(size: NSSize, on visible: NSRect) -> NSRect {
        NSRect(x: visible.midX - size.width / 2, y: visible.midY - size.height / 2, width: size.width, height: size.height)
    }

    private func clamp(_ frame: NSRect, size: NSSize, to visible: NSRect) -> NSRect {
        let x = min(max(frame.origin.x, visible.minX + 8), visible.maxX - size.width - 8)
        let y = min(max(frame.origin.y, visible.minY + 8), visible.maxY - size.height - 8)
        return NSRect(x: x, y: y, width: size.width, height: size.height)
    }
}
