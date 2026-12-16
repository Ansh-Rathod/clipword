import AppKit

/// In-panel modal: dims the list/detail area and floats a Liquid Glass card.
/// Clicking the dimmed area cancels; Esc cancels; Return confirms (the edit
/// sheet keeps ⇧↩ for a newline).
@MainActor
class PaletteSheetView: NSView {
    let card = NSGlassEffectView()
    let cardContent = NSView()
    private let titleLabel = makeLabel(size: 16, weight: .semibold)
    let cancelButton = NSButton(title: "Cancel", target: nil, action: nil)
    let confirmButton = NSButton(title: "Save", target: nil, action: nil)
    var onCancel: (() -> Void)?
    var onConfirm: ((String) -> Void)?
    private let dim = NSView()

    init(title: String, confirmTitle: String, width: CGFloat) {
        super.init(frame: .zero)
        translatesAutoresizingMaskIntoConstraints = false
        dim.wantsLayer = true
        dim.layer?.backgroundColor = NSColor.black.withAlphaComponent(0.28).cgColor
        addSubview(dim)
        dim.pin(to: self)

        card.cornerRadius = 22
        card.translatesAutoresizingMaskIntoConstraints = false
        cardContent.translatesAutoresizingMaskIntoConstraints = false
        card.contentView = cardContent
        addSubview(card)
        NSLayoutConstraint.activate([
            card.centerXAnchor.constraint(equalTo: centerXAnchor),
            card.centerYAnchor.constraint(equalTo: centerYAnchor),
            card.widthAnchor.constraint(equalToConstant: width),
            card.heightAnchor.constraint(lessThanOrEqualTo: heightAnchor, constant: -24),
        ])

        titleLabel.stringValue = title
        for button in [cancelButton, confirmButton] {
            button.bezelStyle = .glass
            button.controlSize = .large
            button.translatesAutoresizingMaskIntoConstraints = false
        }
        cancelButton.target = self
        cancelButton.action = #selector(cancelClicked)
        cancelButton.toolTip = "Cancel (esc)"
        confirmButton.title = confirmTitle
        confirmButton.tintProminence = .primary
        confirmButton.target = self
        confirmButton.action = #selector(confirmClicked)
        confirmButton.toolTip = "\(confirmTitle) (↩)"
        cardContent.addSubview(titleLabel)
        cardContent.addSubview(cancelButton)
        cardContent.addSubview(confirmButton)
        NSLayoutConstraint.activate([
            titleLabel.topAnchor.constraint(equalTo: cardContent.topAnchor, constant: 20),
            titleLabel.leadingAnchor.constraint(equalTo: cardContent.leadingAnchor, constant: 20),
            titleLabel.trailingAnchor.constraint(equalTo: cardContent.trailingAnchor, constant: -20),
            confirmButton.trailingAnchor.constraint(equalTo: cardContent.trailingAnchor, constant: -18),
            confirmButton.bottomAnchor.constraint(equalTo: cardContent.bottomAnchor, constant: -18),
            cancelButton.trailingAnchor.constraint(equalTo: confirmButton.leadingAnchor, constant: -8),
            cancelButton.centerYAnchor.constraint(equalTo: confirmButton.centerYAnchor),
        ])
    }

    required init?(coder: NSCoder) { fatalError() }

    /// Lays `field` between the title and the buttons.
    func embed(_ field: NSView, height: CGFloat?) {
        field.translatesAutoresizingMaskIntoConstraints = false
        cardContent.addSubview(field)
        var constraints = [
            field.topAnchor.constraint(equalTo: titleLabel.bottomAnchor, constant: 12),
            field.leadingAnchor.constraint(equalTo: cardContent.leadingAnchor, constant: 18),
            field.trailingAnchor.constraint(equalTo: cardContent.trailingAnchor, constant: -18),
            confirmButton.topAnchor.constraint(equalTo: field.bottomAnchor, constant: 16),
        ]
        if let height {
            constraints.append(field.heightAnchor.constraint(equalToConstant: height))
        }
        NSLayoutConstraint.activate(constraints)
    }

    override func mouseDown(with event: NSEvent) {
        let point = convert(event.locationInWindow, from: nil)
        if !card.frame.contains(point) {
            onCancel?()
        }
    }

    @objc func cancelClicked() { onCancel?() }
    @objc func confirmClicked() { onConfirm?(currentText) }

    var currentText: String { "" }

    /// Makes the field first responder with its text selected.
    func focusField() {}

    /// Key routing while the sheet is up. Returns true when consumed.
    func handleKey(_ event: NSEvent) -> Bool {
        let flags = event.modifierFlags.intersection([.command, .option, .control, .shift])
        switch Int(event.keyCode) {
        case 53: // esc
            onCancel?()
            return true
        case 36, 76: // return / enter
            if flags.isEmpty || flags == [.command] {
                onConfirm?(currentText)
                return true
            }
            return false
        default:
            return false
        }
    }
}

/// "Edit Content": multi-line monospaced editor. ⇧↩ inserts a newline.
final class EditSheetView: PaletteSheetView {
    private let scroll = NSScrollView()
    let textView = NSTextView()

    init(text: String) {
        super.init(title: "Edit Content", confirmTitle: "Save", width: 480)
        scroll.hasVerticalScroller = true
        scroll.autohidesScrollers = true
        scroll.drawsBackground = false
        scroll.borderType = .noBorder
        scroll.wantsLayer = true
        scroll.layer?.cornerRadius = 10
        scroll.layer?.cornerCurve = .continuous
        scroll.layer?.backgroundColor = NSColor.textBackgroundColor.withAlphaComponent(0.35).cgColor
        textView.isRichText = false
        textView.allowsUndo = true
        textView.font = Theme.mono
        textView.textColor = .labelColor
        textView.drawsBackground = false
        textView.textContainerInset = NSSize(width: 8, height: 8)
        textView.isAutomaticQuoteSubstitutionEnabled = false
        textView.isAutomaticDashSubstitutionEnabled = false
        textView.isAutomaticTextReplacementEnabled = false
        textView.isAutomaticSpellingCorrectionEnabled = false
        textView.isVerticallyResizable = true
        textView.autoresizingMask = [.width]
        textView.textContainer?.widthTracksTextView = true
        textView.string = text
        textView.setAccessibilityLabel("Clip content")
        scroll.documentView = textView
        embed(scroll, height: 220)
    }

    required init?(coder: NSCoder) { fatalError() }

    override var currentText: String { textView.string }

    override func focusField() {
        window?.makeFirstResponder(textView)
        textView.selectAll(nil)
    }

    override func handleKey(_ event: NSEvent) -> Bool {
        let flags = event.modifierFlags.intersection([.command, .option, .control, .shift])
        if (event.keyCode == 36 || event.keyCode == 76), flags == [.shift] {
            textView.insertNewlineIgnoringFieldEditor(nil)
            return true
        }
        return super.handleKey(event)
    }
}

/// "New Folder" / "Rename Folder": single-line name field.
final class FolderSheetView: PaletteSheetView {
    let field = NSTextField()

    init(rename: Bool, name: String) {
        super.init(title: rename ? "Rename Folder" : "New Folder", confirmTitle: rename ? "Rename" : "Create", width: 360)
        field.stringValue = name
        field.placeholderString = "Folder name"
        field.font = Theme.font(14)
        field.bezelStyle = .roundedBezel
        field.controlSize = .large
        field.setAccessibilityLabel("Folder name")
        embed(field, height: nil)
    }

    required init?(coder: NSCoder) { fatalError() }

    override var currentText: String { field.stringValue }

    override func focusField() {
        window?.makeFirstResponder(field)
        field.currentEditor()?.selectAll(nil)
    }
}
