import AppKit
import ImageIO

/// Everything the detail pane shows for one clip or bookmark, extracted on
/// the main actor so the view never touches SwiftData models directly.
struct DetailContent {
    var text: String
    var imageData: Data?
    var appBundleId: String?
    var appName: String
    var category: ClipboardCategory
    var linkURL: URL?
    var folderName: String?
    var charCount: Int
    var wordCount: Int
    var copyCount: Int?
    var pasteCount: Int?
    var events: [ItemActivityEvent]
    var bookmarkedAt: Date?
}

/// Flipped container so scroll content starts at the top.
private final class FlippedView: NSView {
    override var isFlipped: Bool { true }
}

/// Right-hand side of the palette: preview on top (text, image, or link
/// preview card), information + activity below, split 50/50 like the Flutter
/// layout.
@MainActor
final class DetailPaneView: NSView {
    private let placeholder = PlaceholderView()
    private let content = NSView()

    // Preview (top half)
    private let previewContainer = NSView()
    private let textScroll = NSScrollView()
    private let textView = NSTextView()
    private let imageScroll = NSScrollView()
    private let imageDocument = FlippedView()
    private let imageView = NSImageView()
    private let linkScroll = NSScrollView()
    private let linkDocument = FlippedView()
    private let linkStack = NSStackView()
    private let linkImage = ClickableImageView()
    private let linkTitle = NSTextField(wrappingLabelWithString: "")
    private let linkDetail = NSTextField(wrappingLabelWithString: "")
    private let linkURLButton = NSButton()

    // Info (bottom half)
    private let infoScroll = NSScrollView()
    private let infoDocument = FlippedView()
    private let infoStack = NSStackView()

    private var currentLink: URL?
    private var imageAspect: CGFloat = 1
    private var imageHeightConstraint: NSLayoutConstraint?
    var onOpenURL: ((URL) -> Void)?

    /// Longest text rendered in the preview. Larger clips are truncated for
    /// display only (the stored clip is untouched) so selecting a multi-MB
    /// paste never stalls layout.
    static let maxPreviewCharacters = 200_000

    override init(frame: NSRect) {
        super.init(frame: frame)
        translatesAutoresizingMaskIntoConstraints = false
        setUpPreview()
        setUpInfo()

        let divider = HairlineView()
        content.translatesAutoresizingMaskIntoConstraints = false
        previewContainer.translatesAutoresizingMaskIntoConstraints = false
        infoScroll.translatesAutoresizingMaskIntoConstraints = false
        content.addSubview(previewContainer)
        content.addSubview(divider)
        content.addSubview(infoScroll)
        NSLayoutConstraint.activate([
            previewContainer.topAnchor.constraint(equalTo: content.topAnchor),
            previewContainer.leadingAnchor.constraint(equalTo: content.leadingAnchor),
            previewContainer.trailingAnchor.constraint(equalTo: content.trailingAnchor),
            divider.topAnchor.constraint(equalTo: previewContainer.bottomAnchor),
            divider.leadingAnchor.constraint(equalTo: content.leadingAnchor),
            divider.trailingAnchor.constraint(equalTo: content.trailingAnchor),
            infoScroll.topAnchor.constraint(equalTo: divider.bottomAnchor),
            infoScroll.leadingAnchor.constraint(equalTo: content.leadingAnchor),
            infoScroll.trailingAnchor.constraint(equalTo: content.trailingAnchor),
            infoScroll.bottomAnchor.constraint(equalTo: content.bottomAnchor),
            previewContainer.heightAnchor.constraint(equalTo: infoScroll.heightAnchor),
        ])

        addSubview(content)
        addSubview(placeholder)
        content.pin(to: self)
        placeholder.pin(to: self)
        showPlaceholder(symbol: "doc.on.clipboard", title: "Select an item")
    }

    required init?(coder: NSCoder) { fatalError() }

    private func configureScroll(_ scroll: NSScrollView) {
        scroll.drawsBackground = false
        scroll.hasVerticalScroller = true
        scroll.autohidesScrollers = true
        scroll.scrollerStyle = .overlay
        scroll.translatesAutoresizingMaskIntoConstraints = false
    }

    private func setUpPreview() {
        // Text
        configureScroll(textScroll)
        textView.isEditable = false
        textView.isSelectable = true
        textView.drawsBackground = false
        textView.font = Theme.mono
        textView.textColor = .labelColor
        textView.textContainerInset = NSSize(width: 14, height: 14)
        textView.isVerticallyResizable = true
        textView.isHorizontallyResizable = false
        textView.autoresizingMask = [.width]
        textView.textContainer?.widthTracksTextView = true
        textView.layoutManager?.allowsNonContiguousLayout = true
        textView.setAccessibilityLabel("Clip preview")
        textScroll.documentView = textView

        // Image
        configureScroll(imageScroll)
        imageView.imageScaling = .scaleProportionallyUpOrDown
        imageView.imageAlignment = .alignTop
        imageView.translatesAutoresizingMaskIntoConstraints = false
        // The image's pixel size must never push the pane (and the panel)
        // wider: it scales to whatever width the layout gives it.
        Self.ignoreIntrinsicSize(imageView)
        imageView.wantsLayer = true
        imageView.layer?.cornerRadius = 10
        imageView.layer?.cornerCurve = .continuous
        imageView.layer?.masksToBounds = true
        imageDocument.translatesAutoresizingMaskIntoConstraints = false
        imageDocument.addSubview(imageView)
        imageScroll.documentView = imageDocument
        let imageHeight = imageView.heightAnchor.constraint(equalToConstant: 100)
        imageHeightConstraint = imageHeight
        NSLayoutConstraint.activate([
            imageDocument.widthAnchor.constraint(equalTo: imageScroll.contentView.widthAnchor),
            imageView.topAnchor.constraint(equalTo: imageDocument.topAnchor, constant: 14),
            imageView.leadingAnchor.constraint(equalTo: imageDocument.leadingAnchor, constant: 14),
            imageView.trailingAnchor.constraint(equalTo: imageDocument.trailingAnchor, constant: -14),
            imageView.bottomAnchor.constraint(equalTo: imageDocument.bottomAnchor, constant: -14),
            imageHeight,
        ])

        // Link preview card
        configureScroll(linkScroll)
        linkStack.orientation = .vertical
        linkStack.alignment = .leading
        linkStack.spacing = 8
        linkStack.translatesAutoresizingMaskIntoConstraints = false
        linkImage.imageScaling = .scaleProportionallyUpOrDown
        linkImage.wantsLayer = true
        linkImage.layer?.cornerRadius = 10
        linkImage.layer?.cornerCurve = .continuous
        linkImage.layer?.masksToBounds = true
        linkImage.translatesAutoresizingMaskIntoConstraints = false
        Self.ignoreIntrinsicSize(linkImage)
        linkImage.onClick = { [weak self] in self?.openCurrentLink() }
        linkTitle.font = Theme.font(15, .semibold)
        linkTitle.textColor = .labelColor
        linkTitle.maximumNumberOfLines = 3
        linkDetail.font = Theme.font(12.5)
        linkDetail.textColor = .secondaryLabelColor
        linkDetail.maximumNumberOfLines = 6
        linkURLButton.isBordered = false
        linkURLButton.target = self
        linkURLButton.action = #selector(openCurrentLink)
        linkURLButton.lineBreakMode = .byTruncatingMiddle
        linkURLButton.alignment = .left
        [linkImage, linkTitle, linkDetail, linkURLButton].forEach(linkStack.addArrangedSubview)
        linkDocument.translatesAutoresizingMaskIntoConstraints = false
        linkDocument.addSubview(linkStack)
        linkScroll.documentView = linkDocument
        NSLayoutConstraint.activate([
            linkDocument.widthAnchor.constraint(equalTo: linkScroll.contentView.widthAnchor),
            linkStack.topAnchor.constraint(equalTo: linkDocument.topAnchor, constant: 14),
            linkStack.leadingAnchor.constraint(equalTo: linkDocument.leadingAnchor, constant: 14),
            linkStack.trailingAnchor.constraint(equalTo: linkDocument.trailingAnchor, constant: -14),
            linkStack.bottomAnchor.constraint(equalTo: linkDocument.bottomAnchor, constant: -14),
            linkImage.widthAnchor.constraint(equalTo: linkStack.widthAnchor),
            linkImage.heightAnchor.constraint(lessThanOrEqualToConstant: 150),
            linkTitle.widthAnchor.constraint(equalTo: linkStack.widthAnchor),
            linkDetail.widthAnchor.constraint(equalTo: linkStack.widthAnchor),
            linkURLButton.widthAnchor.constraint(lessThanOrEqualTo: linkStack.widthAnchor),
        ])

        for view in [textScroll, imageScroll, linkScroll] {
            previewContainer.addSubview(view)
            view.pin(to: previewContainer)
        }
    }

    private func setUpInfo() {
        configureScroll(infoScroll)
        infoStack.orientation = .vertical
        infoStack.alignment = .leading
        infoStack.spacing = 8
        infoStack.translatesAutoresizingMaskIntoConstraints = false
        infoDocument.translatesAutoresizingMaskIntoConstraints = false
        infoDocument.addSubview(infoStack)
        infoScroll.documentView = infoDocument
        NSLayoutConstraint.activate([
            infoDocument.widthAnchor.constraint(equalTo: infoScroll.contentView.widthAnchor),
            infoStack.topAnchor.constraint(equalTo: infoDocument.topAnchor, constant: 16),
            infoStack.leadingAnchor.constraint(equalTo: infoDocument.leadingAnchor, constant: 18),
            infoStack.trailingAnchor.constraint(equalTo: infoDocument.trailingAnchor, constant: -18),
            infoStack.bottomAnchor.constraint(equalTo: infoDocument.bottomAnchor, constant: -16),
        ])
    }

    // MARK: States

    private(set) var placeholderTitle: String?

    func showPlaceholder(symbol: String, title: String) {
        placeholderTitle = title
        placeholder.configure(symbol: symbol, title: title)
        placeholder.isHidden = false
        content.isHidden = true
    }

    /// Instant, cheap state while the selection is still moving: the row title
    /// as preview text and the content type. The full detail replaces it once
    /// navigation settles.
    func showPending(title: String, previewText: String, category: ClipboardCategory) {
        placeholderTitle = nil
        placeholder.isHidden = true
        content.isHidden = false
        showText(previewText.isEmpty ? title : previewText)
        setInfo(rows: [("Content type", .text(category.label))], events: [])
    }

    func show(_ detail: DetailContent) {
        placeholderTitle = nil
        placeholder.isHidden = true
        content.isHidden = false
        if detail.imageData == nil {
            showText(detail.text)
        }
        var rows: [(String, InfoValue)] = [
            ("Source", .app(bundleId: detail.appBundleId, name: detail.appName)),
            ("Content type", .text(detail.category.label)),
        ]
        if let url = detail.linkURL { rows.append(("Address", .link(url))) }
        if let folder = detail.folderName { rows.append(("Folder", .text(folder))) }
        rows.append(("Characters", .text(detail.charCount.formatted())))
        rows.append(("Words", .text(detail.wordCount.formatted())))
        if let copies = detail.copyCount { rows.append(("Copies", .text(copies.formatted()))) }
        if let pastes = detail.pasteCount { rows.append(("Pastes", .text(pastes.formatted()))) }
        if let bookmarkedAt = detail.bookmarkedAt {
            rows.append(("Bookmarked", .text(bookmarkedAt.formatted(date: .abbreviated, time: .shortened))))
        }
        setInfo(rows: rows, events: detail.events)
    }

    /// Text currently in the preview (tests).
    var displayedText: String { textView.string }

    func showText(_ text: String) {
        textScroll.isHidden = false
        imageScroll.isHidden = true
        linkScroll.isHidden = true
        let display: String
        if text.utf16.count > Self.maxPreviewCharacters {
            display = String(text.prefix(Self.maxPreviewCharacters)) + "\n\n…"
        } else {
            display = text
        }
        if textView.string != display {
            textView.string = display
            textView.font = Theme.mono
            textView.textColor = .labelColor
            textView.scrollToBeginningOfDocument(nil)
        }
    }

    func showImage(_ image: NSImage) {
        textScroll.isHidden = true
        imageScroll.isHidden = false
        linkScroll.isHidden = true
        imageView.image = image
        imageAspect = image.size.width > 0 ? image.size.height / image.size.width : 1
        updateImageHeight()
        imageScroll.contentView.scroll(to: .zero)
    }

    func showLinkPreview(_ record: LinkPreviewRecord, fallbackTitle: String) {
        textScroll.isHidden = true
        imageScroll.isHidden = true
        linkScroll.isHidden = false
        currentLink = record.url
        if let data = record.imageData, let image = NSImage(data: data) {
            linkImage.image = image
            linkImage.isHidden = false
            let aspect = image.size.width > 0 ? image.size.height / image.size.width : 0.5
            linkImage.constraints.filter { $0.identifier == "aspect" }.forEach { $0.isActive = false }
            let ratio = linkImage.heightAnchor.constraint(equalTo: linkImage.widthAnchor, multiplier: aspect)
            ratio.identifier = "aspect"
            ratio.priority = .defaultHigh
            ratio.isActive = true
        } else {
            linkImage.isHidden = true
        }
        linkTitle.stringValue = record.title ?? fallbackTitle
        linkDetail.stringValue = record.detail ?? ""
        linkDetail.isHidden = record.detail == nil
        linkURLButton.attributedTitle = NSAttributedString(string: record.url.absoluteString, attributes: [
            .foregroundColor: Theme.accent,
            .font: Theme.font(12),
        ])
        linkScroll.contentView.scroll(to: .zero)
    }

    override func layout() {
        super.layout()
        updateImageHeight()
    }

    private func updateImageHeight() {
        let width = max(1, imageScroll.contentView.bounds.width - 28)
        imageHeightConstraint?.constant = max(40, width * imageAspect)
    }

    @objc private func openCurrentLink() {
        if let currentLink { onOpenURL?(currentLink) }
    }

    // MARK: Info

    enum InfoValue {
        case text(String)
        case app(bundleId: String?, name: String)
        case link(URL)
    }

    private func setInfo(rows: [(String, InfoValue)], events: [ItemActivityEvent]) {
        infoStack.arrangedSubviews.forEach { $0.removeFromSuperview() }
        infoStack.addArrangedSubview(sectionHeader("Information"))
        for (label, value) in rows {
            infoStack.addArrangedSubview(infoRow(label: label, value: value))
        }
        if !events.isEmpty {
            let header = sectionHeader("Activity")
            infoStack.addArrangedSubview(header)
            infoStack.setCustomSpacing(6, after: header)
            if let previous = infoStack.arrangedSubviews.dropLast().last {
                infoStack.setCustomSpacing(16, after: previous)
            }
            for event in events.prefix(50) {
                let row = activityRow(event)
                infoStack.addArrangedSubview(row)
                row.widthAnchor.constraint(equalTo: infoStack.widthAnchor).isActive = true
            }
        }
    }

    private func sectionHeader(_ text: String) -> NSView {
        let label = makeLabel(text, size: 12, weight: .semibold, color: .secondaryLabelColor)
        return label
    }

    private func infoRow(label: String, value: InfoValue) -> NSView {
        let name = makeLabel(label, size: 12.5, color: .secondaryLabelColor)
        name.widthAnchor.constraint(equalToConstant: 96).isActive = true
        let valueView: NSView
        switch value {
        case .text(let text):
            let field = makeLabel(text, size: 12.5)
            field.isSelectable = true
            valueView = field
        case .app(let bundleId, let appName):
            let icon = NSImageView()
            icon.image = AppNames.icon(for: bundleId) ?? Symbols.image("app", size: 13)
            icon.translatesAutoresizingMaskIntoConstraints = false
            icon.widthAnchor.constraint(equalToConstant: 16).isActive = true
            icon.heightAnchor.constraint(equalToConstant: 16).isActive = true
            let stack = NSStackView(views: [icon, makeLabel(appName, size: 12.5)])
            stack.spacing = 6
            stack.alignment = .centerY
            valueView = stack
        case .link(let url):
            let button = LinkLabel(url: url)
            button.onOpen = { [weak self] in self?.onOpenURL?(url) }
            valueView = button
        }
        let row = NSStackView(views: [name, valueView])
        row.orientation = .horizontal
        if case .app = value { row.alignment = .centerY } else { row.alignment = .firstBaseline }
        row.spacing = 8
        return row
    }

    private func activityRow(_ event: ItemActivityEvent) -> NSView {
        let icon = NSImageView(image: Symbols.image(event.kind == .pasted ? "text.insert" : "doc.on.doc", size: 11) ?? NSImage())
        icon.contentTintColor = .secondaryLabelColor
        let title = makeLabel(event.kind == .pasted ? "Pasted" : "Copied", size: 12.5)
        let date = makeLabel(Self.activityDate(event.date), size: 12, color: .secondaryLabelColor)
        date.alignment = .right
        let spacer = NSView()
        spacer.setContentHuggingPriority(.init(1), for: .horizontal)
        var views: [NSView] = [icon, title]
        if let bundleId = event.applicationBundleId, let appIcon = AppNames.icon(for: bundleId) {
            let appView = NSImageView(image: appIcon)
            appView.toolTip = AppNames.name(for: bundleId)
            appView.translatesAutoresizingMaskIntoConstraints = false
            appView.widthAnchor.constraint(equalToConstant: 14).isActive = true
            appView.heightAnchor.constraint(equalToConstant: 14).isActive = true
            views.append(appView)
        }
        views.append(contentsOf: [spacer, date])
        let row = NSStackView(views: views)
        row.orientation = .horizontal
        row.spacing = 7
        row.translatesAutoresizingMaskIntoConstraints = false
        return row
    }

    private static func ignoreIntrinsicSize(_ view: NSView) {
        for orientation in [NSLayoutConstraint.Orientation.horizontal, .vertical] {
            view.setContentCompressionResistancePriority(.init(1), for: orientation)
            view.setContentHuggingPriority(.init(1), for: orientation)
        }
    }

    static func activityDate(_ date: Date) -> String {
        let calendar = Calendar.current
        if calendar.isDateInToday(date) {
            return "Today, " + date.formatted(date: .omitted, time: .shortened)
        }
        if calendar.isDateInYesterday(date) {
            return "Yesterday, " + date.formatted(date: .omitted, time: .shortened)
        }
        return date.formatted(date: .abbreviated, time: .shortened)
    }

    // MARK: Image decode

    /// Decodes a downsampled image off the main thread (large screenshots
    /// decode in tens of milliseconds).
    nonisolated static func decodeThumbnail(_ data: Data, maxPixel: Int = 1600) async -> NSImage? {
        await Task.detached(priority: .userInitiated) {
            guard let source = CGImageSourceCreateWithData(data as CFData, nil) else { return nil }
            let options: [CFString: Any] = [
                kCGImageSourceCreateThumbnailFromImageAlways: true,
                kCGImageSourceCreateThumbnailWithTransform: true,
                kCGImageSourceShouldCacheImmediately: true,
                kCGImageSourceThumbnailMaxPixelSize: maxPixel,
            ]
            guard let cg = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary) else { return nil }
            return NSImage(cgImage: cg, size: NSSize(width: cg.width, height: cg.height))
        }.value
    }
}

private final class ClickableImageView: NSImageView {
    var onClick: (() -> Void)?

    override func mouseUp(with event: NSEvent) {
        onClick?()
    }

    override func resetCursorRects() {
        addCursorRect(bounds, cursor: .pointingHand)
    }
}

/// Accent-colored, clickable URL text.
private final class LinkLabel: NSTextField {
    var onOpen: (() -> Void)?

    init(url: URL) {
        super.init(frame: .zero)
        isEditable = false
        isSelectable = false
        isBordered = false
        drawsBackground = false
        stringValue = url.absoluteString
        font = Theme.font(12.5)
        textColor = Theme.accent
        lineBreakMode = .byTruncatingMiddle
        maximumNumberOfLines = 1
        setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        toolTip = url.absoluteString
    }

    required init?(coder: NSCoder) { fatalError() }

    override func mouseUp(with event: NSEvent) {
        onOpen?()
    }

    override func resetCursorRects() {
        addCursorRect(bounds, cursor: .pointingHand)
    }
}
