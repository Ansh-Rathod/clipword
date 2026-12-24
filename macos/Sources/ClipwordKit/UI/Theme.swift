import AppKit

/// Design tokens carried over from the Flutter palette (`theme/tokens.dart`),
/// re-expressed with system colors so they track light/dark, the user's accent
/// color and Increase Contrast automatically.
enum Theme {
    static let paletteSize = NSSize(width: 720, height: 520)
    static let panelRadius: CGFloat = 24
    static let iconButtonSize: CGFloat = 36
    static let listWidth: CGFloat = 300
    static let listInset: CGFloat = 12
    static let rowHeight: CGFloat = 30
    static let rowRadius: CGFloat = 8
    static let keycapMin: CGFloat = 18
    static let keycapRadius: CGFloat = 5

    static let settingsSize = NSSize(width: 720, height: 580)
    static let settingsMinSize = NSSize(width: 640, height: 420)

    static var accent: NSColor { .controlAccentColor }
    /// Fill behind the selected row while the list has keyboard focus.
    static var accentFill: NSColor { .selectedContentBackgroundColor }
    static var onAccent: NSColor { .alternateSelectedControlTextColor }
    /// Selected row while the search field (not the list) is active.
    static var selectedIdle: NSColor { NSColor.labelColor.withAlphaComponent(0.10) }
    static var hover: NSColor { NSColor.labelColor.withAlphaComponent(0.05) }
    static var divider: NSColor { NSColor.labelColor.withAlphaComponent(0.09) }
    static var keycapFill: NSColor { NSColor.labelColor.withAlphaComponent(0.08) }
    static var pin: NSColor { .systemOrange }
    static var success: NSColor { .systemGreen }

    static func font(_ size: CGFloat, _ weight: NSFont.Weight = .regular) -> NSFont {
        .systemFont(ofSize: size, weight: weight)
    }

    static let mono = NSFont.monospacedSystemFont(ofSize: 12.5, weight: .regular)
}

/// SF Symbol lookup with a per-(name, size, weight) cache: list rows ask for
/// the same handful of glyphs thousands of times while scrolling.
@MainActor
enum Symbols {
    private static var cache: [String: NSImage] = [:]

    static func image(_ name: String, size: CGFloat = 14, weight: NSFont.Weight = .regular, scale: NSImage.SymbolScale = .medium) -> NSImage? {
        let key = "\(name)|\(size)|\(weight.rawValue)|\(scale.rawValue)"
        if let cached = cache[key] { return cached }
        guard let base = NSImage(systemSymbolName: name, accessibilityDescription: nil)
                ?? NSImage(systemSymbolName: "doc", accessibilityDescription: nil) else { return nil }
        let config = NSImage.SymbolConfiguration(pointSize: size, weight: weight, scale: scale)
        let image = base.withSymbolConfiguration(config) ?? base
        image.isTemplate = true
        cache[key] = image
        return image
    }

    /// A symbol drawn in `color`, resolved each time it draws, so dynamic
    /// colors follow light/dark mode and the accent color. Use this where a
    /// template image can't be tinted, such as text attachments.
    static func tinted(_ name: String, size: CGFloat, weight: NSFont.Weight = .regular, color: NSColor) -> NSImage? {
        guard let symbol = image(name, size: size, weight: weight) else { return nil }
        let tinted = NSImage(size: symbol.size, flipped: false) { rect in
            symbol.draw(in: rect)
            color.set()
            rect.fill(using: .sourceAtop)
            return true
        }
        tinted.isTemplate = false
        return tinted
    }
}

extension NSView {
    /// Pins all four edges to `other` with optional insets.
    func pin(to other: NSView, insets: NSEdgeInsets = NSEdgeInsetsZero) {
        translatesAutoresizingMaskIntoConstraints = false
        NSLayoutConstraint.activate([
            leadingAnchor.constraint(equalTo: other.leadingAnchor, constant: insets.left),
            trailingAnchor.constraint(equalTo: other.trailingAnchor, constant: -insets.right),
            topAnchor.constraint(equalTo: other.topAnchor, constant: insets.top),
            bottomAnchor.constraint(equalTo: other.bottomAnchor, constant: -insets.bottom),
        ])
    }
}

/// A 1pt hairline that re-resolves its dynamic color on appearance changes.
final class HairlineView: NSView {
    private let vertical: Bool

    init(vertical: Bool = false) {
        self.vertical = vertical
        super.init(frame: .zero)
        translatesAutoresizingMaskIntoConstraints = false
        wantsLayer = true
        if vertical {
            widthAnchor.constraint(equalToConstant: 1).isActive = true
        } else {
            heightAnchor.constraint(equalToConstant: 1).isActive = true
        }
    }

    required init?(coder: NSCoder) { fatalError() }

    override var wantsUpdateLayer: Bool { true }

    override func updateLayer() {
        layer?.backgroundColor = Theme.divider.cgColor
    }
}

/// Label factory with the defaults every palette text uses.
@MainActor
func makeLabel(_ text: String = "", size: CGFloat = 13, weight: NSFont.Weight = .regular, color: NSColor = .labelColor) -> NSTextField {
    let label = NSTextField(labelWithString: text)
    label.font = Theme.font(size, weight)
    label.textColor = color
    label.lineBreakMode = .byTruncatingTail
    label.maximumNumberOfLines = 1
    label.translatesAutoresizingMaskIntoConstraints = false
    label.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
    return label
}
