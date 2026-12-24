import AppKit

/// Row highlight states: the Flutter palette drew the selected row with the
/// accent fill while the list had keyboard focus and a neutral fill while the
/// search field did.
enum RowHighlight {
    case none, idle, emphasized
}

/// Table that never takes first responder (the search field keeps the caret so
/// typing always filters) and reports clicks / context clicks by row instead
/// of running AppKit's own selection tracking.
final class PaletteTableView: NSTableView {
    var onClick: ((_ row: Int, _ clickCount: Int) -> Void)?
    var onContextClick: ((_ row: Int) -> NSMenu?)?

    override var acceptsFirstResponder: Bool { false }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func mouseDown(with event: NSEvent) {
        let point = convert(event.locationInWindow, from: nil)
        let row = row(at: point)
        guard row >= 0 else { return }
        onClick?(row, event.clickCount)
    }

    override func menu(for event: NSEvent) -> NSMenu? {
        let point = convert(event.locationInWindow, from: nil)
        let row = row(at: point)
        guard row >= 0 else { return nil }
        return onContextClick?(row)
    }

    /// No native selection drawing; `PaletteRowView` paints the highlight.
    override func drawGrid(inClipRect clipRect: NSRect) {}
}

/// Scroll view that reports user-initiated wheel/trackpad scrolling (the
/// Flutter palette moved keyboard focus to the list when the user scrolled).
final class PaletteScrollView: NSScrollView {
    var onUserScroll: (() -> Void)?

    override func scrollWheel(with event: NSEvent) {
        onUserScroll?()
        super.scrollWheel(with: event)
    }
}

final class PaletteRowView: NSTableRowView {
    var highlight: RowHighlight = .none {
        didSet {
            guard highlight != oldValue else { return }
            needsDisplay = true
        }
    }

    override var isOpaque: Bool { false }

    override func drawBackground(in dirtyRect: NSRect) {
        let fill: NSColor
        switch highlight {
        case .none: return
        case .idle: fill = Theme.selectedIdle
        case .emphasized: fill = Theme.accentFill
        }
        let rect = bounds.insetBy(dx: Theme.listInset, dy: 1)
        fill.setFill()
        NSBezierPath(roundedRect: rect, xRadius: Theme.rowRadius, yRadius: Theme.rowRadius).fill()
    }

    override func drawSelection(in dirtyRect: NSRect) {}
}

/// One reusable cell for every row kind. Layout is done by hand (no Auto
/// Layout, no stack views) so dequeuing a cell during fast scrolling is cheap.
final class PaletteCellView: NSTableCellView {
    enum Kind { case section, item, folder, empty }

    private let kind: Kind
    private let icon = NSImageView()
    private let title = NSTextField(labelWithString: "")
    private let trailing = NSTextField(labelWithString: "")
    private let bookmarkBadge = NSImageView()
    private let pinBadge = NSImageView()
    private let actedBar = NSView()

    private var indented = false
    private var showsBookmark = false
    private var showsPin = false
    private var showsActed = false
    private var highlight: RowHighlight = .none

    init(kind: Kind) {
        self.kind = kind
        super.init(frame: .zero)
        title.lineBreakMode = .byTruncatingTail
        title.maximumNumberOfLines = 1
        title.usesSingleLineMode = true
        title.cell?.truncatesLastVisibleLine = true
        trailing.alignment = .right
        trailing.font = Theme.font(11)
        icon.imageScaling = .scaleProportionallyDown
        bookmarkBadge.image = Symbols.image("bookmark.fill", size: 10)
        pinBadge.image = Symbols.image("pin.fill", size: 10)
        actedBar.wantsLayer = true
        actedBar.layer?.cornerRadius = 1.5
        switch kind {
        case .section:
            title.font = Theme.font(11, .semibold)
            title.textColor = .secondaryLabelColor
            addSubview(title)
        case .empty:
            title.font = Theme.font(12.5)
            title.textColor = .tertiaryLabelColor
            title.stringValue = "Empty folder"
            addSubview(title)
        case .item, .folder:
            title.font = Theme.font(13)
            [actedBar, icon, title, trailing, bookmarkBadge, pinBadge].forEach(addSubview)
        }
        textField = title
        imageView = icon
    }

    required init?(coder: NSCoder) { fatalError() }

    func configureSection(_ text: String) {
        title.stringValue = text
        needsLayout = true
    }

    func configureEmpty(indented: Bool) {
        self.indented = indented
        needsLayout = true
    }

    func configureItem(symbol: String, text: String, bookmarked: Bool, pinned: Bool, acted: Bool, indented: Bool, highlight: RowHighlight) {
        icon.image = Symbols.image(symbol, size: 13)
        title.stringValue = text
        showsBookmark = bookmarked
        showsPin = pinned
        showsActed = acted
        self.indented = indented
        trailing.isHidden = true
        apply(highlight: highlight, force: true)
        needsLayout = true
    }

    func configureFolder(name: String, count: Int, collapsed: Bool, highlight: RowHighlight) {
        icon.image = Symbols.image(collapsed ? "chevron.right" : "chevron.down", size: 10, weight: .semibold)
        title.stringValue = name
        trailing.stringValue = count == 1 ? "1 item" : "\(count) items"
        trailing.isHidden = false
        showsBookmark = false
        showsPin = false
        showsActed = false
        indented = false
        apply(highlight: highlight, force: true)
        needsLayout = true
    }

    func apply(highlight: RowHighlight, force: Bool = false) {
        guard force || highlight != self.highlight else { return }
        self.highlight = highlight
        let emphasized = highlight == .emphasized
        let primary: NSColor = emphasized ? Theme.onAccent : .labelColor
        title.textColor = primary
        icon.contentTintColor = emphasized ? Theme.onAccent : (kind == .folder ? .secondaryLabelColor : .labelColor)
        trailing.textColor = emphasized ? Theme.onAccent.withAlphaComponent(0.8) : .secondaryLabelColor
        bookmarkBadge.contentTintColor = emphasized ? Theme.onAccent : Theme.accent
        pinBadge.contentTintColor = emphasized ? Theme.onAccent : Theme.pin
        actedBar.layer?.backgroundColor = (emphasized ? Theme.onAccent : Theme.accent).cgColor
        bookmarkBadge.isHidden = !showsBookmark
        pinBadge.isHidden = !showsPin
        actedBar.isHidden = !showsActed
    }

    override func layout() {
        super.layout()
        let height = bounds.height
        let inset = Theme.listInset
        switch kind {
        case .section:
            let h: CGFloat = 14
            title.frame = NSRect(x: inset + 8, y: 3, width: bounds.width - inset * 2 - 16, height: h)
        case .empty:
            let x = inset + 8 + (indented ? 28 : 0)
            title.frame = NSRect(x: x, y: (height - 16) / 2, width: bounds.width - x - inset, height: 16)
        case .item, .folder:
            var x = inset + (indented ? 20 : 8)
            let right = bounds.width - inset - 10
            if showsActed {
                actedBar.frame = NSRect(x: x, y: (height - 16) / 2, width: 3, height: 16)
                x += 9
            }
            let iconSize: CGFloat = kind == .folder ? 12 : 16
            icon.frame = NSRect(x: x, y: (height - iconSize) / 2, width: iconSize, height: iconSize)
            x += iconSize + 9
            var titleRight = right
            if kind == .folder {
                let width = ceil(trailing.intrinsicContentSize.width)
                trailing.frame = NSRect(x: right - width, y: (height - 14) / 2, width: width, height: 14)
                titleRight = right - width - 8
            } else {
                var badgeX = right
                if showsPin {
                    badgeX -= 11
                    pinBadge.frame = NSRect(x: badgeX, y: (height - 11) / 2, width: 11, height: 11)
                    badgeX -= 4
                }
                if showsBookmark {
                    badgeX -= 10
                    bookmarkBadge.frame = NSRect(x: badgeX, y: (height - 11) / 2, width: 10, height: 11)
                    badgeX -= 4
                }
                titleRight = badgeX - 4
            }
            let titleHeight: CGFloat = 17
            title.frame = NSRect(x: x, y: (height - titleHeight) / 2, width: max(0, titleRight - x), height: titleHeight)
        }
    }
}

/// Owns the table and bridges it to `PaletteModel`. Selection changes only
/// re-style the rows that changed — never a reload — so holding an arrow key
/// stays smooth even with tens of thousands of rows.
@MainActor
final class PaletteListController: NSObject, NSTableViewDataSource, NSTableViewDelegate {
    let model: PaletteModel
    let tableView = PaletteTableView()
    let scrollView = PaletteScrollView()
    /// Item id that shows the "just acted on" accent bar.
    var recentlyActedID: UUID? {
        didSet {
            guard recentlyActedID != oldValue else { return }
            reloadVisibleRows()
        }
    }

    var onActivate: (() -> Void)?
    var onSelectionChanged: (() -> Void)?
    var onListFocus: (() -> Void)?
    var menuForEntry: ((PaletteEntry) -> NSMenu?)?

    private var highlightedRow = -1

    init(model: PaletteModel) {
        self.model = model
        super.init()
        let column = NSTableColumn(identifier: NSUserInterfaceItemIdentifier("main"))
        column.resizingMask = .autoresizingMask
        tableView.addTableColumn(column)
        tableView.headerView = nil
        tableView.style = .plain
        tableView.backgroundColor = .clear
        tableView.intercellSpacing = .zero
        tableView.rowHeight = Theme.rowHeight
        tableView.usesAutomaticRowHeights = false
        tableView.selectionHighlightStyle = .none
        tableView.allowsEmptySelection = true
        tableView.focusRingType = .none
        tableView.columnAutoresizingStyle = .uniformColumnAutoresizingStyle
        tableView.dataSource = self
        tableView.delegate = self
        tableView.setAccessibilityLabel("Clipboard items")
        tableView.onClick = { [weak self] row, clicks in self?.clicked(row: row, clickCount: clicks) }
        tableView.onContextClick = { [weak self] row in
            guard let self, self.model.entries.indices.contains(row) else { return nil }
            return self.menuForEntry?(self.model.entries[row])
        }

        scrollView.documentView = tableView
        scrollView.drawsBackground = false
        scrollView.hasVerticalScroller = true
        scrollView.autohidesScrollers = true
        scrollView.scrollerStyle = .overlay
        scrollView.automaticallyAdjustsContentInsets = false
        scrollView.contentInsets = NSEdgeInsets(top: 4, left: 0, bottom: 8, right: 0)
        scrollView.onUserScroll = { [weak self] in self?.onListFocus?() }
    }

    // MARK: Data

    func numberOfRows(in tableView: NSTableView) -> Int {
        model.entries.count
    }

    func tableView(_ tableView: NSTableView, rowViewForRow row: Int) -> NSTableRowView? {
        let id = NSUserInterfaceItemIdentifier("row")
        let view = (tableView.makeView(withIdentifier: id, owner: nil) as? PaletteRowView) ?? {
            let created = PaletteRowView()
            created.identifier = id
            return created
        }()
        view.highlight = highlight(forRow: row)
        return view
    }

    func tableView(_ tableView: NSTableView, viewFor tableColumn: NSTableColumn?, row: Int) -> NSView? {
        guard model.entries.indices.contains(row) else { return nil }
        let entry = model.entries[row]
        switch entry.kind {
        case .section:
            let cell = dequeue(.section)
            cell.configureSection(entry.title)
            return cell
        case .emptyFolder:
            let cell = dequeue(.empty)
            cell.configureEmpty(indented: entry.indented)
            return cell
        case .folder:
            let cell = dequeue(.folder)
            cell.configureFolder(name: entry.title, count: entry.count, collapsed: entry.collapsed, highlight: highlight(forRow: row))
            return cell
        case .history:
            let cell = dequeue(.item)
            guard let item = entry.history else { return cell }
            cell.configureItem(
                symbol: Self.symbol(type: item.contentType, category: item.category),
                text: item.displayTitle,
                bookmarked: item.isBookmarked,
                pinned: item.isPinned,
                acted: recentlyActedID == item.id,
                indented: false,
                highlight: highlight(forRow: row)
            )
            return cell
        case .bookmark:
            let cell = dequeue(.item)
            guard let item = entry.bookmark else { return cell }
            cell.configureItem(
                symbol: Self.symbol(type: item.contentType, category: item.category),
                text: item.displayTitle,
                bookmarked: false,
                pinned: false,
                acted: recentlyActedID == item.id,
                indented: entry.indented,
                highlight: highlight(forRow: row)
            )
            return cell
        }
    }

    func tableView(_ tableView: NSTableView, shouldSelectRow row: Int) -> Bool { false }

    func tableView(_ tableView: NSTableView, isGroupRow row: Int) -> Bool { false }

    private func dequeue(_ kind: PaletteCellView.Kind) -> PaletteCellView {
        let id = NSUserInterfaceItemIdentifier("cell.\(kind)")
        if let cell = tableView.makeView(withIdentifier: id, owner: nil) as? PaletteCellView {
            return cell
        }
        let cell = PaletteCellView(kind: kind)
        cell.identifier = id
        return cell
    }

    static func symbol(type: ContentType, category: ClipboardCategory) -> String {
        if type == .image { return "photo" }
        if type == .file { return "doc" }
        return category.systemImage
    }

    // MARK: Highlight

    private func highlight(forRow row: Int) -> RowHighlight {
        guard row == model.selectedEntryIndex else { return .none }
        return model.listFocused ? .emphasized : .idle
    }

    /// Full reload — only after the entries actually changed.
    func reload() {
        tableView.reloadData()
        highlightedRow = model.selectedEntryIndex ?? -1
    }

    /// Re-styles the previously and newly selected rows (and nothing else).
    func refreshHighlight() {
        let newRow = model.selectedEntryIndex ?? -1
        var rows: [Int] = [newRow]
        if highlightedRow != newRow { rows.append(highlightedRow) }
        highlightedRow = newRow
        for row in rows where row >= 0 && row < tableView.numberOfRows {
            let state = highlight(forRow: row)
            (tableView.rowView(atRow: row, makeIfNecessary: false) as? PaletteRowView)?.highlight = state
            (tableView.view(atColumn: 0, row: row, makeIfNecessary: false) as? PaletteCellView)?.apply(highlight: state)
        }
    }

    private func reloadVisibleRows() {
        let visible = tableView.rows(in: tableView.visibleRect)
        guard visible.length > 0 else { return }
        tableView.reloadData(forRowIndexes: IndexSet(integersIn: visible.location..<(visible.location + visible.length)), columnIndexes: [0])
    }

    // MARK: Scrolling

    func isRowFullyVisible(_ row: Int) -> Bool {
        guard row >= 0, row < tableView.numberOfRows else { return true }
        let rect = tableView.rect(ofRow: row)
        let visible = scrollView.contentView.documentVisibleRect
        return rect.minY >= visible.minY - 0.5 && rect.maxY <= visible.maxY + 0.5
    }

    /// Scrolls the minimum distance to reveal `row`. Moving up onto the first
    /// row under a section header also reveals the header; reaching the first
    /// selectable row scrolls fully to the top.
    func reveal(row: Int, movingUp: Bool) {
        guard row >= 0, row < tableView.numberOfRows else { return }
        if movingUp, model.selectableRows.first == row {
            scroll(toY: -scrollView.contentInsets.top)
            return
        }
        var target = tableView.rect(ofRow: row)
        if movingUp, row > 0, model.entries[row - 1].kind == .section {
            target = target.union(tableView.rect(ofRow: row - 1))
        }
        let visible = scrollView.contentView.documentVisibleRect
        if target.minY < visible.minY {
            scroll(toY: target.minY)
        } else if target.maxY > visible.maxY {
            scroll(toY: target.maxY - visible.height)
        }
    }

    func scroll(toY y: CGFloat) {
        let clip = scrollView.contentView
        let maxY = max(-scrollView.contentInsets.top, tableView.frame.height - clip.bounds.height + scrollView.contentInsets.bottom)
        let clamped = min(max(y, -scrollView.contentInsets.top), maxY)
        clip.scroll(to: NSPoint(x: 0, y: clamped))
        scrollView.reflectScrolledClipView(clip)
    }

    var scrollOffset: CGFloat {
        get { scrollView.contentView.bounds.origin.y }
        set { scroll(toY: newValue) }
    }

    // MARK: Mouse

    private func clicked(row: Int, clickCount: Int) {
        guard model.selectEntry(at: row) else { return }
        model.listFocused = true
        refreshHighlight()
        onSelectionChanged?()
        onListFocus?()
        if clickCount == 2 {
            onActivate?()
        }
    }
}
