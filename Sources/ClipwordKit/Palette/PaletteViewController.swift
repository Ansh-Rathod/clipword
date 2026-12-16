import AppKit
import Carbon.HIToolbox
import Defaults
import KeyboardShortcuts

enum PaletteTarget {
    case history(HistoryItem)
    case bookmark(BookmarkItem)
}

enum PaletteAction {
    case copy, paste, addToStack, edit, toggleBookmark, togglePin, delete
}

enum FolderSheetMode {
    case createWithHistory(UUID)
    case createWithBookmark(UUID)
    case rename(UUID, String)
}

/// Borderless single-line search field. The palette keeps it first responder
/// at all times (the list never takes focus), so typing always filters.
final class PaletteSearchField: NSTextField {
    override init(frame: NSRect) {
        super.init(frame: frame)
        isBordered = false
        isBezeled = false
        drawsBackground = false
        focusRingType = .none
        font = Theme.font(17)
        textColor = .labelColor
        usesSingleLineMode = true
        lineBreakMode = .byTruncatingTail
        cell?.isScrollable = true
        cell?.wraps = false
        translatesAutoresizingMaskIntoConstraints = false
        setAccessibilityLabel("Search")
    }

    required init?(coder: NSCoder) { fatalError() }
}

/// The palette: search row, sectioned list, detail pane and footer on a
/// Liquid Glass panel. Owns all keyboard handling for the panel.
@MainActor
final class PaletteViewController: NSViewController, NSTextFieldDelegate {
    let store: HistoryStore
    let model: PaletteModel
    let list: PaletteListController

    // Host hooks
    var onHide: (() -> Void)?
    var onShowSettings: (() -> Void)?
    var onQuit: (() -> Void)?
    /// The open-Clipword hotkey pressed while the palette is key.
    var onOpenShortcut: (() -> Void)?
    var onOpenURL: ((URL) -> Void)?

    // Views
    let glass = NSGlassEffectView()
    let backdrop = PaletteBackdropView()
    private var opacityObservation: Defaults.Observation?
    let searchField = PaletteSearchField()
    private let searchIcon = NSImageView()
    private(set) var backButton: NSButton!
    private(set) var filterChip: FilterChipButton!
    private(set) var gearButton: NSButton!
    let detail = DetailPaneView()
    private let emptyView = PlaceholderView()
    private let bodyView = NSView()
    private let leftPill = FooterPill()
    private let rightPill = FooterPill()
    private let toast = ToastView()
    private(set) var sheet: PaletteSheetView?

    // State
    private var scrollOffsets: [PaletteSource: CGFloat] = [:]
    private var rebuildScheduled = false
    private var nextRebuildPolicy: SelectionPolicy?
    private var searchGeneration = 0
    private var searchTask: Task<Void, Never>?
    private var lastSearchedQuery = ""
    private var detailGeneration = 0
    private var detailWork: DispatchWorkItem?
    private var displayedDetailKey: EntryKey?
    private var footerSignature = ""
    private var actedClearWork: DispatchWorkItem?

    /// Delay before the full detail (image decode, activity, link preview)
    /// loads. Short enough to feel instant, long enough that holding an arrow
    /// key never decodes images for rows it is only passing through.
    static let detailDelay: TimeInterval = 0.1

    init(store: HistoryStore) {
        self.store = store
        let collapsed = Set(Defaults[.collapsedFolderIDs].compactMap(UUID.init(uuidString:)))
        model = PaletteModel(store: store, collapsedFolderIDs: collapsed)
        list = PaletteListController(model: model)
        super.init(nibName: nil, bundle: nil)
        store.onListChange = { [weak self] in self?.storeDidChange() }
        store.onAction = { [weak self] event in self?.presentAction(event.kind, itemID: event.itemID) }
        store.deferredSearch = { [weak self] in self?.scheduleSearch() }
        lastSearchedQuery = store.searchQuery
    }

    required init?(coder: NSCoder) { fatalError() }

    // MARK: Layout

    override func loadView() {
        glass.cornerRadius = Theme.panelRadius
        glass.style = .regular
        let content = NSView()
        glass.contentView = content
        // Solid layer under the content, over the glass: its opacity is the
        // "Background opacity" setting (0 = pure glass).
        content.addSubview(backdrop)
        backdrop.pin(to: content)
        backdrop.opacity = Defaults[.paletteOpacity]
        opacityObservation = Defaults.observe(.paletteOpacity, options: []) { [weak self] change in
            Task { @MainActor in self?.backdrop.opacity = change.newValue }
        }
        // The root clips everything to the panel's rounded shape, so the
        // window's alpha (and therefore its shadow) is exactly that shape.
        let root = PaletteRootView()
        root.addSubview(glass)
        glass.pin(to: root)
        view = root

        backButton = makeGlassIconButton(symbol: "chevron.left", label: "Back to Recents", target: self, action: #selector(backClicked))
        gearButton = makeGlassIconButton(symbol: "gearshape", label: "Settings", target: self, action: #selector(settingsClicked))
        filterChip = FilterChipButton(target: self, action: #selector(filterClicked))

        searchIcon.image = Symbols.image("magnifyingglass", size: 17, weight: .medium)
        searchIcon.contentTintColor = .secondaryLabelColor
        searchIcon.translatesAutoresizingMaskIntoConstraints = false
        searchField.delegate = self

        let searchRow = NSView()
        searchRow.translatesAutoresizingMaskIntoConstraints = false
        [searchIcon, backButton, searchField, filterChip, gearButton].forEach { searchRow.addSubview($0!) }

        let topLine = HairlineView()
        let bottomLine = HairlineView()
        let midLine = HairlineView(vertical: true)

        bodyView.translatesAutoresizingMaskIntoConstraints = false
        let listView = list.scrollView
        listView.translatesAutoresizingMaskIntoConstraints = false
        bodyView.addSubview(listView)
        bodyView.addSubview(midLine)
        bodyView.addSubview(detail)
        bodyView.addSubview(emptyView)
        bodyView.addSubview(toast)
        emptyView.pin(to: bodyView)

        let footer = NSView()
        footer.translatesAutoresizingMaskIntoConstraints = false
        footer.addSubview(leftPill)
        footer.addSubview(rightPill)

        [searchRow, topLine, bodyView, bottomLine, footer].forEach(content.addSubview)

        NSLayoutConstraint.activate([
            searchRow.topAnchor.constraint(equalTo: content.topAnchor),
            searchRow.leadingAnchor.constraint(equalTo: content.leadingAnchor),
            searchRow.trailingAnchor.constraint(equalTo: content.trailingAnchor),
            searchRow.heightAnchor.constraint(equalToConstant: 56),

            searchIcon.leadingAnchor.constraint(equalTo: searchRow.leadingAnchor, constant: 22),
            searchIcon.centerYAnchor.constraint(equalTo: searchRow.centerYAnchor),
            searchIcon.widthAnchor.constraint(equalToConstant: 20),
            backButton.leadingAnchor.constraint(equalTo: searchRow.leadingAnchor, constant: 12),
            backButton.centerYAnchor.constraint(equalTo: searchRow.centerYAnchor),
            searchField.leadingAnchor.constraint(equalTo: searchRow.leadingAnchor, constant: 54),
            searchField.centerYAnchor.constraint(equalTo: searchRow.centerYAnchor),
            searchField.trailingAnchor.constraint(equalTo: filterChip.leadingAnchor, constant: -10),
            filterChip.centerYAnchor.constraint(equalTo: searchRow.centerYAnchor),
            filterChip.trailingAnchor.constraint(equalTo: gearButton.leadingAnchor, constant: -8),
            filterChip.widthAnchor.constraint(lessThanOrEqualToConstant: 260),
            gearButton.trailingAnchor.constraint(equalTo: searchRow.trailingAnchor, constant: -12),
            gearButton.centerYAnchor.constraint(equalTo: searchRow.centerYAnchor),

            topLine.topAnchor.constraint(equalTo: searchRow.bottomAnchor),
            topLine.leadingAnchor.constraint(equalTo: content.leadingAnchor),
            topLine.trailingAnchor.constraint(equalTo: content.trailingAnchor),

            bodyView.topAnchor.constraint(equalTo: topLine.bottomAnchor),
            bodyView.leadingAnchor.constraint(equalTo: content.leadingAnchor),
            bodyView.trailingAnchor.constraint(equalTo: content.trailingAnchor),

            listView.topAnchor.constraint(equalTo: bodyView.topAnchor),
            listView.bottomAnchor.constraint(equalTo: bodyView.bottomAnchor),
            listView.leadingAnchor.constraint(equalTo: bodyView.leadingAnchor),
            listView.widthAnchor.constraint(equalToConstant: Theme.listWidth),
            midLine.topAnchor.constraint(equalTo: bodyView.topAnchor),
            midLine.bottomAnchor.constraint(equalTo: bodyView.bottomAnchor),
            midLine.leadingAnchor.constraint(equalTo: listView.trailingAnchor),
            detail.topAnchor.constraint(equalTo: bodyView.topAnchor),
            detail.bottomAnchor.constraint(equalTo: bodyView.bottomAnchor),
            detail.leadingAnchor.constraint(equalTo: midLine.trailingAnchor),
            detail.trailingAnchor.constraint(equalTo: bodyView.trailingAnchor),

            toast.topAnchor.constraint(equalTo: bodyView.topAnchor, constant: 14),
            toast.centerXAnchor.constraint(equalTo: bodyView.centerXAnchor),

            bottomLine.topAnchor.constraint(equalTo: bodyView.bottomAnchor),
            bottomLine.leadingAnchor.constraint(equalTo: content.leadingAnchor),
            bottomLine.trailingAnchor.constraint(equalTo: content.trailingAnchor),

            footer.topAnchor.constraint(equalTo: bottomLine.bottomAnchor),
            footer.leadingAnchor.constraint(equalTo: content.leadingAnchor),
            footer.trailingAnchor.constraint(equalTo: content.trailingAnchor),
            footer.bottomAnchor.constraint(equalTo: content.bottomAnchor),
            footer.heightAnchor.constraint(equalToConstant: 54),
            leftPill.leadingAnchor.constraint(equalTo: footer.leadingAnchor, constant: 12),
            leftPill.centerYAnchor.constraint(equalTo: footer.centerYAnchor),
            rightPill.trailingAnchor.constraint(equalTo: footer.trailingAnchor, constant: -12),
            rightPill.centerYAnchor.constraint(equalTo: footer.centerYAnchor),
            rightPill.leadingAnchor.constraint(greaterThanOrEqualTo: leftPill.trailingAnchor, constant: 12),
        ])

        list.onActivate = { [weak self] in self?.activatePrimary() }
        list.onSelectionChanged = { [weak self] in self?.selectionDidChange() }
        list.onListFocus = { [weak self] in self?.focusList() }
        list.menuForEntry = { [weak self] entry in self?.menu(for: entry) }
        detail.onOpenURL = { [weak self] url in self?.onOpenURL?(url) }

        model.rebuild(policy: .follow)
        list.reload()
        refreshChrome()
        selectionDidChange()
    }

    // MARK: Lifecycle (driven by the window controller)

    func paletteWillShow() {
        if model.builtRevision != store.listRevision {
            rebuildNow(policy: .follow)
        }
        model.listFocused = false
        list.refreshHighlight()
        refreshChrome()
        focusSearch(selectAll: false)
        if let row = model.selectedEntryIndex, !list.isRowFullyVisible(row) {
            list.reveal(row: row, movingUp: false)
        }
    }

    func paletteDidHide() {
        dismissSheet()
    }

    // MARK: Focus

    var searchHasFocus: Bool {
        guard let editor = searchField.currentEditor() else { return false }
        return view.window?.firstResponder === editor
    }

    func focusSearch(selectAll: Bool = false) {
        guard let window = view.window, sheet == nil else { return }
        if !searchHasFocus {
            window.makeFirstResponder(searchField)
        }
        if let editor = searchField.currentEditor() {
            let length = (searchField.stringValue as NSString).length
            editor.selectedRange = selectAll ? NSRange(location: 0, length: length) : NSRange(location: length, length: 0)
        }
    }

    /// Typing / clicking in the field: the highlight goes back to idle.
    private func setSearchActive() {
        guard model.listFocused else { return }
        model.listFocused = false
        list.refreshHighlight()
    }

    private func focusList() {
        guard !model.listFocused else { return }
        model.listFocused = true
        list.refreshHighlight()
    }

    // MARK: Keyboard

    /// Single entry point for every key press in the panel (installed as a
    /// local event monitor, so it runs before menus and the field editor).
    /// Returns true when the event was consumed.
    func handleKeyDown(_ event: NSEvent) -> Bool {
        let flags = event.modifierFlags.intersection([.command, .option, .control, .shift])
        let chars = event.charactersIgnoringModifiers?.lowercased() ?? ""
        let keyCode = Int(event.keyCode)

        if let sheet {
            if sheet.handleKey(event) { return true }
            if flags == [.command] {
                switch chars {
                case "w": onHide?(); return true
                case "q": onQuit?(); return true
                case ",": onShowSettings?(); return true
                default: return false
                }
            }
            return false
        }

        if isOpenShortcut(event) {
            onOpenShortcut?()
            return true
        }

        let plainOrShift = flags.isDisjoint(with: [.command, .option, .control])
        switch keyCode {
        case kVK_DownArrow where plainOrShift:
            move(1); return true
        case kVK_UpArrow where plainOrShift:
            move(-1); return true
        case kVK_PageDown where plainOrShift:
            move(8); return true
        case kVK_PageUp where plainOrShift:
            move(-8); return true
        case kVK_Home where plainOrShift:
            moveToStart(); return true
        case kVK_End where plainOrShift:
            moveToEnd(); return true
        case kVK_Return, kVK_ANSI_KeypadEnter:
            switch flags {
            case []: activatePrimary(); return true
            case [.command]: activatePrimary(secondary: true); return true
            case [.shift]: activatePrimary(withoutFormatting: true); return true
            case [.command, .shift]: activatePrimary(secondary: true, withoutFormatting: true); return true
            default: return false
            }
        case kVK_Escape where flags.isEmpty:
            escape(); return true
        case kVK_Delete where flags == [.command], kVK_ForwardDelete where flags == [.command]:
            performOnSelection(.delete); return true
        case kVK_Tab:
            return true
        default:
            break
        }

        if flags == [.command] {
            switch chars {
            case "b": toggleSource()
            case "k": showActionsMenu()
            case "/": focusSearch(); setSearchActive()
            case "e": performOnSelection(.edit)
            case ",": onShowSettings?()
            case "w": onHide?()
            case "q": onQuit?()
            case "c":
                if !model.listFocused, searchHasFocus, let editor = searchField.currentEditor(), editor.selectedRange.length > 0 {
                    return false // copy the selected query text
                }
                performOnSelection(.copy)
            case "a":
                setSearchActive()
                focusSearch(selectAll: true)
            case "x", "v", "z":
                setSearchActive()
                focusSearch()
                return false // field editor handles cut / paste / undo
            default:
                return false
            }
            return true
        }
        if flags == [.command, .shift] {
            switch chars {
            case "v": performOnSelection(.addToStack); return true
            case "z": focusSearch(); return false
            default: return false
            }
        }
        if flags == [.option] {
            switch chars {
            case "b": performOnSelection(.toggleBookmark); return true
            case "p": performOnSelection(.togglePin); return true
            default: break
            }
        }
        // Anything else is typing: make sure it lands in the search field.
        if flags.isDisjoint(with: [.command, .control]), !searchHasFocus {
            focusSearch()
        }
        return false
    }

    private func isOpenShortcut(_ event: NSEvent) -> Bool {
        guard let shortcut = KeyboardShortcuts.getShortcut(for: .openClipword),
              let pressed = KeyboardShortcuts.Shortcut(event: event) else { return false }
        return pressed == shortcut
    }

    func escape() {
        if sheet != nil {
            dismissSheet()
            return
        }
        if !searchField.stringValue.isEmpty {
            setQuery("")
        } else if store.timeFilter.isActive {
            applyFilters(time: .any)
        } else {
            onHide?()
        }
    }

    // MARK: Navigation

    func move(_ delta: Int) {
        guard sheet == nil else { return }
        // If the user scrolled the selection out of view, the first press only
        // brings it back instead of jumping from an invisible row.
        if let current = model.selectedEntryIndex, !list.isRowFullyVisible(current) {
            focusList()
            list.reveal(row: current, movingUp: delta < 0)
            return
        }
        let previous = model.selection
        model.move(by: delta)
        list.refreshHighlight()
        if let row = model.selectedEntryIndex {
            list.reveal(row: row, movingUp: delta < 0)
        }
        if model.selection != previous { selectionDidChange() }
    }

    func moveToStart() {
        guard sheet == nil else { return }
        let previous = model.selection
        model.moveToStart()
        list.refreshHighlight()
        list.scroll(toY: -list.scrollView.contentInsets.top)
        if model.selection != previous { selectionDidChange() }
    }

    func moveToEnd() {
        guard sheet == nil else { return }
        let previous = model.selection
        model.moveToEnd()
        list.refreshHighlight()
        list.scroll(toY: .greatestFiniteMagnitude)
        if model.selection != previous { selectionDidChange() }
    }

    // MARK: Source

    func toggleSource() {
        setSource(model.source.other)
    }

    func setSource(_ source: PaletteSource) {
        guard source != model.source, sheet == nil else { return }
        scrollOffsets[model.source] = list.scrollOffset
        model.setSource(source)
        list.reload()
        list.scrollOffset = scrollOffsets[source] ?? -list.scrollView.contentInsets.top
        refreshChrome()
        selectionDidChange()
    }

    @objc private func backClicked() { setSource(.history) }
    @objc private func settingsClicked() { onShowSettings?() }

    @objc private func filterClicked() {
        let menu = PaletteMenus.filterMenu(store: store, palette: self)
        let point = NSPoint(x: 0, y: filterChip.bounds.height + 6)
        menu.popUp(positioning: nil, at: point, in: filterChip)
    }

    /// E2E hook: pops a submenu of the filter menu (path like "When/Custom
    /// Range") at the chip.
    func showFilterSubmenu(_ path: String) {
        var menu = PaletteMenus.filterMenu(store: store, palette: self)
        for title in path.split(separator: "/") {
            guard let item = menu.items.first(where: { $0.title == title }), let submenu = item.submenu else { return }
            menu.removeItem(item)
            item.submenu = nil
            menu = submenu
        }
        let submenu = menu
        submenu.popUp(positioning: nil, at: NSPoint(x: 0, y: filterChip.bounds.height + 6), in: filterChip)
    }

    // MARK: Search & filters

    func controlTextDidChange(_ obj: Notification) {
        setSearchActive()
        queryChanged(searchField.stringValue)
    }

    /// Sets the query programmatically (Esc clears it).
    func setQuery(_ query: String) {
        searchField.stringValue = query
        queryChanged(query)
    }

    private func queryChanged(_ query: String) {
        store.searchQuery = query
        if model.source == .bookmarks {
            rebuildNow(policy: .first)
        }
        scheduleSearch()
    }

    /// Coalesced, off-main text search over the filtered history. Every
    /// keystroke supersedes the previous run; only the latest result commits.
    func scheduleSearch() {
        searchGeneration += 1
        let generation = searchGeneration
        searchTask?.cancel()
        let query = store.searchQuery
        searchTask = Task { @MainActor [weak self] in
            guard let self else { return }
            if !query.isEmpty {
                try? await Task.sleep(nanoseconds: 35_000_000)
            }
            guard !Task.isCancelled, generation == self.searchGeneration else { return }
            let base = self.store.filteredBeforeSearch()
            let result: [HistoryItem]
            if query.isEmpty {
                result = base
            } else {
                let texts = base.map { (plainText: $0.plainText, title: $0.title) }
                let mode = Defaults[.searchMode]
                let indices = await Task.detached(priority: .userInitiated) {
                    SearchService.searchIndices(query: query, mode: mode, in: texts)
                }.value
                guard generation == self.searchGeneration else { return }
                result = indices.map { base[$0] }
            }
            if query != self.lastSearchedQuery {
                self.lastSearchedQuery = query
                if self.model.source == .history {
                    self.nextRebuildPolicy = .first
                }
            }
            self.store.commitFilteredItems(result)
            self.searchDidFinish?()
        }
    }

    /// Test hook: fires after each search commit.
    var searchDidFinish: (() -> Void)?

    /// Changes any of the Type / App / When filters. Pass `.some(nil)` to clear.
    func applyFilters(category: ClipboardCategory?? = nil, app: String?? = nil, time: HistoryTimeFilter? = nil) {
        if let category { store.activeCategory = category }
        if let app { store.activeAppBundleId = app }
        if let time { store.timeFilter = time }
        store.applyFilters()
        if model.source == .bookmarks {
            rebuildNow(policy: .follow)
        }
        refreshChrome()
    }

    private func filterTitle() -> String {
        var parts: [String] = []
        if store.timeFilter.isActive { parts.append(store.timeFilter.label) }
        if let category = store.activeCategory { parts.append(category.label) }
        if let app = store.activeAppBundleId { parts.append(AppNames.name(for: app)) }
        return parts.isEmpty ? "Filter" : parts.joined(separator: " · ")
    }

    private func filterSymbol() -> String {
        if let category = store.activeCategory { return category.systemImage }
        if store.activeAppBundleId != nil { return "app.badge" }
        if store.timeFilter.isActive { return "calendar" }
        return "line.3.horizontal.decrease"
    }

    var isFiltering: Bool {
        !store.searchQuery.isEmpty || store.activeCategory != nil || store.activeAppBundleId != nil || store.timeFilter.isActive
    }

    // MARK: Rebuild

    private func storeDidChange() {
        guard !rebuildScheduled else { return }
        rebuildScheduled = true
        DispatchQueue.main.async { [weak self] in
            guard let self else { return }
            self.rebuildScheduled = false
            let policy = self.nextRebuildPolicy ?? .follow
            self.nextRebuildPolicy = nil
            guard policy == .first || self.model.builtRevision != self.store.listRevision else { return }
            self.rebuildNow(policy: policy)
        }
    }

    func rebuildNow(policy: SelectionPolicy) {
        let previous = model.selection
        model.rebuild(policy: policy)
        list.reload()
        if policy == .first {
            list.scroll(toY: -list.scrollView.contentInsets.top)
        }
        refreshChrome()
        if model.selection != previous {
            selectionDidChange()
        } else {
            // Same row, but its content may have changed (edit, OCR, pin).
            displayedDetailKey = nil
            selectionDidChange()
        }
    }

    /// Search-row icon, placeholder, filter chip, empty state and footer.
    func refreshChrome() {
        let bookmarks = model.source == .bookmarks
        backButton.isHidden = !bookmarks
        searchIcon.isHidden = bookmarks
        searchField.placeholderString = bookmarks ? "Search bookmarks" : "Search clipboard history"
        filterChip.update(symbol: filterSymbol(), title: filterTitle(), emphasized: store.activeCategory != nil || store.activeAppBundleId != nil || store.timeFilter.isActive)

        let empty = model.isEmpty
        emptyView.isHidden = !empty
        list.scrollView.isHidden = empty
        detail.isHidden = empty
        if empty {
            let filtering = isFiltering
            let title = bookmarks
                ? (filtering ? "No bookmarks match" : "No bookmarks yet")
                : (filtering ? "No items match" : "No clips yet")
            let symbol = filtering ? "line.3.horizontal.decrease.circle" : (bookmarks ? "bookmark" : "doc.on.clipboard")
            emptyView.configure(symbol: symbol, title: title)
        }
        updateFooter()
    }

    var emptyTitle: String? { model.isEmpty ? emptyView.title : nil }

    // MARK: Footer

    private func updateFooter() {
        let pasteFirst = Defaults[.pasteAutomatically]
        let entry = model.selectedEntry
        let sourceTitle = model.source == .bookmarks ? "Recents" : "Bookmarks"
        var signature = "\(sourceTitle)|"
        var primary: String?
        var secondary: String?
        if let entry {
            if entry.kind == .folder {
                primary = entry.collapsed ? "Expand" : "Collapse"
            } else {
                primary = pasteFirst ? "Paste" : "Copy"
                secondary = pasteFirst ? "Copy" : "Paste"
            }
        }
        let showActions = entry?.kind == .history || entry?.kind == .bookmark
        signature += "\(primary ?? "")|\(secondary ?? "")|\(showActions)"
        guard signature != footerSignature else { return }
        footerSignature = signature

        let sourceSegment = FooterSegment(title: sourceTitle, keys: ["⌘", "B"])
        sourceSegment.handler = { [weak self] in self?.toggleSource() }
        leftPill.setSegments([sourceSegment])

        var segments: [FooterSegment] = []
        if let primary {
            let segment = FooterSegment(title: primary, keys: ["↩"])
            segment.handler = { [weak self] in self?.activatePrimary() }
            segments.append(segment)
        }
        if let secondary {
            let segment = FooterSegment(title: secondary, keys: ["⌘", "↩"])
            segment.handler = { [weak self] in self?.activatePrimary(secondary: true) }
            segments.append(segment)
        }
        if showActions {
            let segment = FooterSegment(title: "Actions", keys: ["⌘", "K"])
            segment.handler = { [weak self] in self?.showActionsMenu() }
            segments.append(segment)
        }
        rightPill.setSegments(segments)
    }

    /// Footer labels, for tests.
    var footerSignatureForTesting: String { footerSignature }

    // MARK: Detail

    func selectionDidChange() {
        updateFooter()
        detailWork?.cancel()
        detailGeneration += 1
        let generation = detailGeneration
        guard let entry = model.selectedEntry, let key = entry.key else {
            displayedDetailKey = nil
            detail.showPlaceholder(symbol: "doc.on.clipboard", title: "Select an item")
            return
        }
        if displayedDetailKey == key { return }
        displayedDetailKey = key
        switch entry.kind {
        case .folder:
            detail.showPlaceholder(symbol: "folder.fill", title: entry.title)
            return
        case .history:
            guard let item = entry.history else { return }
            detail.showPending(title: item.displayTitle, previewText: Self.previewHead(item.plainText), category: item.category)
        case .bookmark:
            guard let item = entry.bookmark else { return }
            detail.showPending(title: item.displayTitle, previewText: Self.previewHead(item.plainText), category: item.category)
        default:
            return
        }
        let work = DispatchWorkItem { [weak self] in
            self?.loadFullDetail(key: key, generation: generation)
        }
        detailWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + Self.detailDelay, execute: work)
    }

    private static func previewHead(_ text: String?) -> String {
        guard let text else { return "" }
        return text.utf16.count > 4000 ? String(text.prefix(4000)) : text
    }

    /// Loads the full detail synchronously (tests) instead of after the delay.
    func flushDetail() {
        guard let work = detailWork, !work.isCancelled else { return }
        work.perform()
        work.cancel()
    }

    private func loadFullDetail(key: EntryKey, generation: Int) {
        guard generation == detailGeneration, let entry = model.selectedEntry, entry.key == key else { return }
        let content: DetailContent
        switch entry.kind {
        case .history:
            guard let item = entry.history else { return }
            content = DetailContent(
                text: item.plainText ?? item.displayTitle,
                imageData: item.contentType == .image ? item.imageData : nil,
                appBundleId: item.applicationBundleId,
                appName: AppNames.name(for: item.applicationBundleId),
                category: item.category,
                linkURL: ContentClassifier.linkPreviewURL(from: item.plainText),
                folderName: nil,
                charCount: item.charCount,
                wordCount: item.wordCount,
                copyCount: item.copyCount,
                pasteCount: item.pasteCount,
                events: item.activityTimeline,
                bookmarkedAt: nil
            )
        case .bookmark:
            guard let item = entry.bookmark else { return }
            content = DetailContent(
                text: item.plainText ?? item.displayTitle,
                imageData: item.contentType == .image ? item.imageData : nil,
                appBundleId: item.applicationBundleId,
                appName: AppNames.name(for: item.applicationBundleId),
                category: item.category,
                linkURL: ContentClassifier.linkPreviewURL(from: item.plainText),
                folderName: item.folder?.name,
                charCount: item.charCount,
                wordCount: item.wordCount,
                copyCount: nil,
                pasteCount: nil,
                events: [],
                bookmarkedAt: item.bookmarkedAt
            )
        default:
            return
        }
        detail.show(content)
        if let data = content.imageData {
            Task { @MainActor [weak self] in
                guard let image = await DetailPaneView.decodeThumbnail(data) else { return }
                guard let self, generation == self.detailGeneration else { return }
                self.detail.showImage(image)
            }
        } else if let url = content.linkURL, Defaults[.loadLinkPreviews] {
            let fallback = content.text
            Task { @MainActor [weak self] in
                let record = await LinkPreviewService.shared.preview(for: url)
                guard let self, generation == self.detailGeneration, !record.failed else { return }
                self.detail.showLinkPreview(record, fallbackTitle: fallback)
            }
        }
    }

    // MARK: Actions

    private var selectedTarget: PaletteTarget? {
        guard let entry = model.selectedEntry else { return nil }
        if let item = entry.history { return .history(item) }
        if let item = entry.bookmark { return .bookmark(item) }
        return nil
    }

    func performOnSelection(_ action: PaletteAction) {
        if action == .delete, let entry = model.selectedEntry, entry.kind == .folder, let id = entry.folderID {
            deleteFolder(id)
            return
        }
        guard let target = selectedTarget else { return }
        perform(action, on: target)
    }

    func activatePrimary(secondary: Bool = false, withoutFormatting: Bool = false) {
        guard sheet == nil, let entry = model.selectedEntry else { return }
        if entry.kind == .folder {
            if !secondary, let id = entry.folderID { toggleFolder(id) }
            return
        }
        let pasteFirst = Defaults[.pasteAutomatically]
        let paste = secondary ? !pasteFirst : pasteFirst
        guard let target = selectedTarget else { return }
        deliver(target, paste: paste, withoutFormatting: withoutFormatting)
    }

    private func deliver(_ target: PaletteTarget, paste: Bool, withoutFormatting: Bool) {
        switch target {
        case .history(let item):
            store.select(item, paste: paste, withoutFormatting: withoutFormatting)
        case .bookmark(let item):
            store.selectBookmark(item, paste: paste, withoutFormatting: withoutFormatting)
            if !paste { presentAction(.copied, itemID: item.id) }
        }
        if paste { onHide?() }
    }

    func perform(_ action: PaletteAction, on target: PaletteTarget) {
        guard sheet == nil else { return }
        switch (action, target) {
        case (.copy, _):
            deliver(target, paste: false, withoutFormatting: false)
        case (.paste, _):
            deliver(target, paste: true, withoutFormatting: false)
        case (.addToStack, .history(let item)):
            store.addToPasteStack(item)
        case (.edit, .history(let item)):
            presentEditSheet(text: item.plainText ?? "") { [weak self] text in
                self?.store.updateContent(item, content: text)
            }
        case (.edit, .bookmark(let item)):
            presentEditSheet(text: item.plainText ?? "") { [weak self] text in
                self?.store.updateBookmarkContent(item, content: text)
            }
        case (.toggleBookmark, .history(let item)):
            store.toggleBookmark(item)
        case (.togglePin, .history(let item)):
            model.mutate { store.togglePin(item) }
            afterMutation()
        case (.delete, .history(let item)):
            model.mutate { store.delete(item) }
            afterMutation()
        case (.delete, .bookmark(let item)):
            model.mutate { store.deleteBookmark(item) }
            afterMutation()
        default:
            break // bookmark rows have no pin / stack / bookmark toggle
        }
    }

    private func afterMutation() {
        list.reload()
        if let row = model.selectedEntryIndex, !list.isRowFullyVisible(row) {
            list.reveal(row: row, movingUp: false)
        }
        refreshChrome()
        selectionDidChange()
    }

    func toggleFolder(_ id: UUID) {
        model.toggleFolder(id)
        list.reload()
        refreshChrome()
        footerSignature = ""
        updateFooter()
    }

    func deleteFolder(_ id: UUID) {
        guard let folder = store.folder(id: id) else { return }
        model.mutate { store.deleteFolder(folder) }
        afterMutation()
    }

    func bookmark(_ item: HistoryItem, inFolder folderID: UUID?) {
        store.bookmark(item, in: folderID.flatMap(store.folder(id:)))
    }

    func move(_ item: BookmarkItem, toFolder folderID: UUID?) {
        model.mutate { store.moveBookmark(item, to: folderID.flatMap(store.folder(id:))) }
        afterMutation()
    }

    func showActionsMenu() {
        guard let entry = model.selectedEntry, let row = model.selectedEntryIndex, let menu = menu(for: entry) else { return }
        let rect = list.tableView.rect(ofRow: row)
        menu.popUp(positioning: nil, at: NSPoint(x: rect.minX + 24, y: rect.maxY + 2), in: list.tableView)
    }

    func menu(for entry: PaletteEntry) -> NSMenu? {
        switch entry.kind {
        case .history: entry.history.map { PaletteMenus.historyMenu($0, store: store, palette: self) }
        case .bookmark: entry.bookmark.map { PaletteMenus.bookmarkMenu($0, store: store, palette: self) }
        case .folder: entry.folderID.flatMap(store.folder(id:)).map { PaletteMenus.folderMenu($0, palette: self) }
        default: nil
        }
    }

    // MARK: Toast

    func presentAction(_ kind: HistoryActionKind, itemID: UUID) {
        toast.show(kind: kind)
        list.recentlyActedID = itemID
        actedClearWork?.cancel()
        let work = DispatchWorkItem { [weak self] in
            if self?.list.recentlyActedID == itemID { self?.list.recentlyActedID = nil }
        }
        actedClearWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.75, execute: work)
    }

    // MARK: Sheets

    func presentEditSheet(text: String, onSave: @escaping (String) -> Void) {
        let sheet = EditSheetView(text: text)
        present(sheet) { [weak self] value in
            onSave(value)
            self?.displayedDetailKey = nil
            self?.selectionDidChange()
            self?.flushDetail()
        }
    }

    func presentFolderSheet(_ mode: FolderSheetMode) {
        let rename: Bool
        let name: String
        if case .rename(_, let current) = mode {
            rename = true
            name = current
        } else {
            rename = false
            name = ""
        }
        let sheet = FolderSheetView(rename: rename, name: name)
        present(sheet) { [weak self] value in
            guard let self else { return }
            switch mode {
            case .createWithHistory(let id):
                let folder = self.store.createFolder(named: value)
                if let item = self.store.items.first(where: { $0.id == id }) {
                    self.store.bookmark(item, in: folder)
                }
            case .createWithBookmark(let id):
                let folder = self.store.createFolder(named: value)
                if let item = self.store.bookmarks.first(where: { $0.id == id }) {
                    self.move(item, toFolder: folder.id)
                }
            case .rename(let id, _):
                if let folder = self.store.folder(id: id) {
                    self.store.renameFolder(folder, to: value)
                }
            }
        }
    }

    private func present(_ sheet: PaletteSheetView, onConfirm: @escaping (String) -> Void) {
        dismissSheet()
        self.sheet = sheet
        sheet.onCancel = { [weak self] in self?.dismissSheet() }
        sheet.onConfirm = { [weak self] value in
            self?.dismissSheet()
            onConfirm(value)
        }
        bodyView.addSubview(sheet, positioned: .above, relativeTo: nil)
        sheet.pin(to: bodyView)
        bodyView.layoutSubtreeIfNeeded()
        sheet.focusField()
    }

    func dismissSheet() {
        guard let sheet else { return }
        sheet.removeFromSuperview()
        self.sheet = nil
        focusSearch()
    }
}
