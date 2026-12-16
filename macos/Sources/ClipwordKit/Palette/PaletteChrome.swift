import AppKit

/// Round Liquid Glass icon button (gear, back).
@MainActor
func makeGlassIconButton(symbol: String, label: String, target: AnyObject?, action: Selector?) -> NSButton {
    let button = NSButton(image: Symbols.image(symbol, size: 14, weight: .medium) ?? NSImage(), target: target, action: action)
    button.bezelStyle = .glass
    button.borderShape = .circle
    button.controlSize = .large
    button.imagePosition = .imageOnly
    button.setAccessibilityLabel(label)
    button.toolTip = label
    button.translatesAutoresizingMaskIntoConstraints = false
    NSLayoutConstraint.activate([
        button.widthAnchor.constraint(equalToConstant: Theme.iconButtonSize),
        button.heightAnchor.constraint(equalToConstant: Theme.iconButtonSize),
    ])
    return button
}

/// Capsule glass button that opens the filter menu: "<icon> Filter ⌄", tinted
/// with the accent color while any filter is active.
final class FilterChipButton: NSButton {
    init(target: AnyObject?, action: Selector?) {
        super.init(frame: .zero)
        self.target = target
        self.action = action
        bezelStyle = .glass
        borderShape = .capsule
        controlSize = .large
        imagePosition = .imageLeading
        imageHugsTitle = true
        translatesAutoresizingMaskIntoConstraints = false
        heightAnchor.constraint(equalToConstant: Theme.iconButtonSize).isActive = true
        setAccessibilityLabel("Filter")
    }

    required init?(coder: NSCoder) { fatalError() }

    func update(symbol: String, title: String, emphasized: Bool) {
        image = Symbols.image(symbol, size: 12, weight: .medium)
        let tint: NSColor = emphasized ? Theme.accent : .labelColor
        contentTintColor = tint
        let text = NSMutableAttributedString(
            string: title + " ",
            attributes: [.font: Theme.font(13, .medium), .foregroundColor: tint]
        )
        // Same color as the title, so the chevron matches the theme (and the
        // accent when filters are on) instead of a fixed gray.
        if let chevron = Symbols.tinted("chevron.down", size: 9, weight: .bold, color: tint) {
            let attachment = NSTextAttachment()
            attachment.image = chevron
            attachment.bounds = NSRect(x: 0, y: 1, width: chevron.size.width, height: chevron.size.height)
            text.append(NSAttributedString(attachment: attachment))
        }
        attributedTitle = text
        toolTip = emphasized ? "Filters: \(title)" : "Filter by date, type or app"
    }
}

/// Small rounded key glyph ("⌘", "B", "↩", "esc").
final class KeycapView: NSView {
    private let label = NSTextField(labelWithString: "")
    private let icon = NSImageView()

    init(text: String) {
        super.init(frame: .zero)
        setUp()
        label.stringValue = text
        icon.isHidden = true
    }

    init(symbol: String) {
        super.init(frame: .zero)
        setUp()
        icon.image = Symbols.image(symbol, size: 9, weight: .semibold)
        label.isHidden = true
    }

    required init?(coder: NSCoder) { fatalError() }

    private func setUp() {
        wantsLayer = true
        layer?.cornerRadius = Theme.keycapRadius
        layer?.cornerCurve = .continuous
        translatesAutoresizingMaskIntoConstraints = false
        label.font = Theme.font(11, .semibold)
        label.textColor = .secondaryLabelColor
        label.alignment = .center
        label.translatesAutoresizingMaskIntoConstraints = false
        icon.contentTintColor = .secondaryLabelColor
        icon.translatesAutoresizingMaskIntoConstraints = false
        addSubview(label)
        addSubview(icon)
        NSLayoutConstraint.activate([
            heightAnchor.constraint(equalToConstant: Theme.keycapMin),
            widthAnchor.constraint(greaterThanOrEqualToConstant: Theme.keycapMin),
            label.centerYAnchor.constraint(equalTo: centerYAnchor),
            label.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 4),
            label.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -4),
            icon.centerXAnchor.constraint(equalTo: centerXAnchor),
            icon.centerYAnchor.constraint(equalTo: centerYAnchor),
        ])
    }

    var tint: NSColor = .secondaryLabelColor {
        didSet {
            label.textColor = tint
            icon.contentTintColor = tint
        }
    }

    override var wantsUpdateLayer: Bool { true }

    override func updateLayer() {
        layer?.backgroundColor = Theme.keycapFill.cgColor
    }
}

/// A clickable "Title ⌘ K" group inside a footer pill.
final class FooterSegment: NSControl {
    private let stack = NSStackView()
    private let titleLabel = makeLabel(size: 13, weight: .medium)
    private var keycaps: [KeycapView] = []
    private var hovered = false {
        didSet { needsDisplay = true }
    }
    var handler: (() -> Void)?

    init(title: String, keys: [String]) {
        super.init(frame: .zero)
        translatesAutoresizingMaskIntoConstraints = false
        stack.orientation = .horizontal
        stack.spacing = 2
        stack.alignment = .centerY
        stack.translatesAutoresizingMaskIntoConstraints = false
        titleLabel.lineBreakMode = .byClipping
        titleLabel.setContentCompressionResistancePriority(.required, for: .horizontal)
        addSubview(stack)
        NSLayoutConstraint.activate([
            stack.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 10),
            stack.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -8),
            stack.topAnchor.constraint(equalTo: topAnchor, constant: 4),
            stack.bottomAnchor.constraint(equalTo: bottomAnchor, constant: -4),
        ])
        configure(title: title, keys: keys)
        setAccessibilityRole(.button)
    }

    required init?(coder: NSCoder) { fatalError() }

    func configure(title: String, keys: [String]) {
        titleLabel.stringValue = title
        setAccessibilityLabel(title)
        stack.arrangedSubviews.forEach { $0.removeFromSuperview() }
        stack.addArrangedSubview(titleLabel)
        stack.setCustomSpacing(6, after: titleLabel)
        keycaps = keys.map { key in
            key == "↩" ? KeycapView(symbol: "return") : KeycapView(text: key)
        }
        keycaps.forEach(stack.addArrangedSubview)
    }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        trackingAreas.forEach(removeTrackingArea)
        addTrackingArea(NSTrackingArea(rect: bounds, options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect], owner: self))
    }

    override func mouseEntered(with event: NSEvent) { hovered = true }
    override func mouseExited(with event: NSEvent) { hovered = false }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func mouseDown(with event: NSEvent) {}

    override func mouseUp(with event: NSEvent) {
        let point = convert(event.locationInWindow, from: nil)
        guard bounds.contains(point) else { return }
        handler?()
    }

    override func draw(_ dirtyRect: NSRect) {
        guard hovered else { return }
        NSColor.labelColor.withAlphaComponent(0.08).setFill()
        let radius = bounds.height / 2
        NSBezierPath(roundedRect: bounds, xRadius: radius, yRadius: radius).fill()
    }

    override func resetCursorRects() {
        addCursorRect(bounds, cursor: .pointingHand)
    }
}

/// Interactive Liquid Glass capsule holding one or more footer segments,
/// separated by hairlines — the macOS 26 grouped-toolbar-item look.
final class FooterPill: NSView {
    private let glass = NSGlassEffectView()
    private let stack = NSStackView()

    override init(frame: NSRect) {
        super.init(frame: frame)
        translatesAutoresizingMaskIntoConstraints = false
        glass.cornerRadius = 17
        glass.style = .regular
        if #available(macOS 27.0, *) {
            glass.effectIsInteractive = true
        }
        stack.orientation = .horizontal
        stack.alignment = .centerY
        stack.spacing = 4
        stack.edgeInsets = NSEdgeInsets(top: 3, left: 4, bottom: 3, right: 4)
        let content = NSView()
        content.addSubview(stack)
        stack.pin(to: content)
        glass.contentView = content
        addSubview(glass)
        glass.pin(to: self)
        heightAnchor.constraint(equalToConstant: 34).isActive = true
    }

    required init?(coder: NSCoder) { fatalError() }

    func setSegments(_ segments: [FooterSegment]) {
        stack.arrangedSubviews.forEach { $0.removeFromSuperview() }
        for (index, segment) in segments.enumerated() {
            if index > 0 {
                let line = HairlineView(vertical: true)
                line.heightAnchor.constraint(equalToConstant: 16).isActive = true
                stack.addArrangedSubview(line)
            }
            stack.addArrangedSubview(segment)
        }
        isHidden = segments.isEmpty
    }
}

/// Transient glass capsule ("Copied", "Pinned", …) shown over the list.
final class ToastView: NSView {
    private let glass = NSGlassEffectView()
    private let icon = NSImageView()
    private let label = makeLabel(size: 13, weight: .medium)
    private var hideWork: DispatchWorkItem?

    override init(frame: NSRect) {
        super.init(frame: frame)
        translatesAutoresizingMaskIntoConstraints = false
        glass.cornerRadius = 16
        let content = NSView()
        let row = NSStackView(views: [icon, label])
        row.orientation = .horizontal
        row.spacing = 8
        row.edgeInsets = NSEdgeInsets(top: 7, left: 12, bottom: 7, right: 14)
        content.addSubview(row)
        row.pin(to: content)
        glass.contentView = content
        addSubview(glass)
        glass.pin(to: self)
        alphaValue = 0
        isHidden = true
        setAccessibilityRole(.staticText)
    }

    required init?(coder: NSCoder) { fatalError() }

    override func hitTest(_ point: NSPoint) -> NSView? { nil }

    func show(kind: HistoryActionKind) {
        let (title, symbol, color): (String, String, NSColor) = switch kind {
        case .copied: ("Copied", "checkmark.circle.fill", Theme.success)
        case .pasted: ("Pasted", "checkmark.circle.fill", Theme.success)
        case .bookmarked: ("Bookmarked", "bookmark.fill", Theme.accent)
        case .unbookmarked: ("Removed bookmark", "bookmark", .secondaryLabelColor)
        case .pinned: ("Pinned", "pin.fill", Theme.pin)
        case .unpinned: ("Unpinned", "pin", .secondaryLabelColor)
        }
        label.stringValue = title
        icon.image = Symbols.image(symbol, size: 13, weight: .semibold)
        icon.contentTintColor = color
        setAccessibilityLabel(title)
        NSAccessibility.post(element: self, notification: .announcementRequested, userInfo: [
            .announcement: title, .priority: NSAccessibilityPriorityLevel.medium.rawValue,
        ])
        hideWork?.cancel()
        isHidden = false
        NSAnimationContext.runAnimationGroup { context in
            context.duration = 0.15
            animator().alphaValue = 1
        }
        let work = DispatchWorkItem { [weak self] in
            guard let self else { return }
            NSAnimationContext.runAnimationGroup({ context in
                context.duration = 0.3
                self.animator().alphaValue = 0
            }, completionHandler: {
                if self.alphaValue == 0 { self.isHidden = true }
            })
        }
        hideWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.4, execute: work)
    }
}

/// Centered SF Symbol + caption (empty list, "Select an item", "Folder").
final class PlaceholderView: NSView {
    private let icon = NSImageView()
    private let label = makeLabel(size: 15, color: .secondaryLabelColor)

    override init(frame: NSRect) {
        super.init(frame: frame)
        translatesAutoresizingMaskIntoConstraints = false
        icon.contentTintColor = .tertiaryLabelColor
        label.alignment = .center
        let stack = NSStackView(views: [icon, label])
        stack.orientation = .vertical
        stack.spacing = 10
        stack.translatesAutoresizingMaskIntoConstraints = false
        addSubview(stack)
        NSLayoutConstraint.activate([
            stack.centerXAnchor.constraint(equalTo: centerXAnchor),
            stack.centerYAnchor.constraint(equalTo: centerYAnchor),
            stack.leadingAnchor.constraint(greaterThanOrEqualTo: leadingAnchor, constant: 16),
        ])
    }

    required init?(coder: NSCoder) { fatalError() }

    func configure(symbol: String, title: String) {
        icon.image = Symbols.image(symbol, size: 30, weight: .light)
        label.stringValue = title
    }

    var title: String { label.stringValue }
}

/// Root of the palette: transparent, clipped to the panel's continuous
/// rounded rectangle so nothing (including the window shadow) shows the
/// window's own rectangular or system-rounded frame.
final class PaletteRootView: NSView {
    override init(frame: NSRect) {
        super.init(frame: frame)
        wantsLayer = true
        layer?.cornerRadius = Theme.panelRadius
        layer?.cornerCurve = .continuous
        layer?.masksToBounds = true
        layer?.backgroundColor = .clear
    }

    required init?(coder: NSCoder) { fatalError() }

    override var isOpaque: Bool { false }
}

/// Window-background fill drawn over the glass at a user-chosen opacity.
/// Drawn (not a layer color) so it follows light/dark mode changes.
final class PaletteBackdropView: NSView {
    var opacity: Double = 0 {
        didSet {
            let clamped = min(max(opacity, 0), 1)
            if clamped != opacity { opacity = clamped; return }
            isHidden = opacity <= 0.001
            needsDisplay = true
        }
    }

    override var isOpaque: Bool { false }

    override func hitTest(_ point: NSPoint) -> NSView? { nil }

    override func draw(_ dirtyRect: NSRect) {
        NSColor.windowBackgroundColor.withAlphaComponent(opacity).setFill()
        dirtyRect.fill()
    }
}
