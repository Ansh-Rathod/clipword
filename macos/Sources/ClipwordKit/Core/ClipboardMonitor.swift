import AppKit
import Defaults
import Foundation

@MainActor
final class ClipboardMonitor {
    private var timer: Timer?
    private lazy var lastChangeCount = AppEnvironment.pasteboard.changeCount
    var onNewCopy: ((NSPasteboard) -> Void)?

    init() {}

    func start() {
        stop()
        let interval = Defaults[.clipboardCheckInterval]
        timer = Timer.scheduledTimer(withTimeInterval: interval, repeats: true) { [weak self] _ in
            Task { @MainActor in
                self?.checkClipboard()
            }
        }
        RunLoop.main.add(timer!, forMode: .common)
    }

    func stop() {
        timer?.invalidate()
        timer = nil
    }

    private func checkClipboard() {
        let pasteboard = AppEnvironment.pasteboard
        guard pasteboard.changeCount != lastChangeCount else { return }
        lastChangeCount = pasteboard.changeCount
        onNewCopy?(pasteboard)
    }
}
