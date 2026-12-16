import AppKit

/// `NSMenuItem` that runs a closure. Menus are rebuilt on every open, so the
/// closures can capture the item they act on directly.
final class ClosureMenuItem: NSMenuItem {
    private let handler: () -> Void

    init(_ title: String, key: String = "", modifiers: NSEvent.ModifierFlags = [], symbol: String? = nil, checked: Bool = false, handler: @escaping () -> Void) {
        self.handler = handler
        super.init(title: title, action: #selector(invoke), keyEquivalent: key)
        target = self
        keyEquivalentModifierMask = modifiers
        if let symbol {
            image = NSImage(systemSymbolName: symbol, accessibilityDescription: nil)
        }
        state = checked ? .on : .off
    }

    required init(coder: NSCoder) { fatalError() }

    @objc private func invoke() { handler() }
}

extension NSMenu {
    @discardableResult
    func add(_ title: String, key: String = "", modifiers: NSEvent.ModifierFlags = [], symbol: String? = nil, checked: Bool = false, handler: @escaping () -> Void) -> NSMenuItem {
        let item = ClosureMenuItem(title, key: key, modifiers: modifiers, symbol: symbol, checked: checked, handler: handler)
        addItem(item)
        return item
    }

    func addSubmenu(_ title: String, symbol: String? = nil, build: (NSMenu) -> Void) {
        let item = NSMenuItem(title: title, action: nil, keyEquivalent: "")
        if let symbol {
            item.image = NSImage(systemSymbolName: symbol, accessibilityDescription: nil)
        }
        let child = NSMenu(title: title)
        child.autoenablesItems = false
        build(child)
        item.submenu = child
        addItem(item)
    }

    func addSeparator() {
        addItem(.separator())
    }
}

/// Builds the palette's menus. Actions route back through `PaletteViewController`.
@MainActor
enum PaletteMenus {
    static let backspace = String(UnicodeScalar(NSBackspaceCharacter)!)

    static func historyMenu(_ item: HistoryItem, store: HistoryStore, palette: PaletteViewController) -> NSMenu {
        let menu = NSMenu()
        menu.autoenablesItems = false
        menu.add("Copy", key: "c", modifiers: .command, symbol: "doc.on.doc") {
            palette.perform(.copy, on: .history(item))
        }
        menu.add("Paste", symbol: "doc.on.clipboard") {
            palette.perform(.paste, on: .history(item))
        }
        menu.add("Add to Paste Stack", key: "v", modifiers: [.command, .shift], symbol: "square.stack") {
            palette.perform(.addToStack, on: .history(item))
        }
        menu.addSeparator()
        menu.add("Edit…", key: "e", modifiers: .command, symbol: "pencil") {
            palette.perform(.edit, on: .history(item))
        }
        menu.add(item.isBookmarked ? "Remove Bookmark" : "Bookmark", key: "b", modifiers: .option, symbol: item.isBookmarked ? "bookmark.slash" : "bookmark") {
            palette.perform(.toggleBookmark, on: .history(item))
        }
        let currentFolder = item.isBookmarked ? store.folder(forHistoryItem: item)?.id : nil
        menu.addSubmenu("Add to Folder", symbol: "folder") { sub in
            for folder in store.folders {
                sub.add(folder.name, checked: folder.id == currentFolder) {
                    palette.bookmark(item, inFolder: folder.id)
                }
            }
            if !store.folders.isEmpty { sub.addSeparator() }
            sub.add("New Folder…") {
                palette.presentFolderSheet(.createWithHistory(item.id))
            }
        }
        menu.add(item.isPinned ? "Unpin" : "Pin", key: "p", modifiers: .option, symbol: item.isPinned ? "pin.slash" : "pin") {
            palette.perform(.togglePin, on: .history(item))
        }
        menu.addSeparator()
        menu.add("Delete", key: backspace, modifiers: .command, symbol: "trash") {
            palette.perform(.delete, on: .history(item))
        }
        return menu
    }

    static func bookmarkMenu(_ item: BookmarkItem, store: HistoryStore, palette: PaletteViewController) -> NSMenu {
        let menu = NSMenu()
        menu.autoenablesItems = false
        menu.add("Copy", key: "c", modifiers: .command, symbol: "doc.on.doc") {
            palette.perform(.copy, on: .bookmark(item))
        }
        menu.add("Paste", symbol: "doc.on.clipboard") {
            palette.perform(.paste, on: .bookmark(item))
        }
        menu.addSeparator()
        menu.add("Edit…", key: "e", modifiers: .command, symbol: "pencil") {
            palette.perform(.edit, on: .bookmark(item))
        }
        menu.addSubmenu("Move to Folder", symbol: "folder") { sub in
            sub.add("Unfiled", checked: item.folder == nil) {
                palette.move(item, toFolder: nil)
            }
            if !store.folders.isEmpty { sub.addSeparator() }
            for folder in store.folders {
                sub.add(folder.name, checked: item.folder?.id == folder.id) {
                    palette.move(item, toFolder: folder.id)
                }
            }
            sub.addSeparator()
            sub.add("New Folder…") {
                palette.presentFolderSheet(.createWithBookmark(item.id))
            }
        }
        menu.add("Remove Bookmark", key: backspace, modifiers: .command, symbol: "bookmark.slash") {
            palette.perform(.delete, on: .bookmark(item))
        }
        return menu
    }

    static func folderMenu(_ folder: BookmarkFolder, palette: PaletteViewController) -> NSMenu {
        let menu = NSMenu()
        menu.autoenablesItems = false
        let collapsed = palette.model.isCollapsed(folder.id)
        menu.add(collapsed ? "Expand" : "Collapse", symbol: collapsed ? "chevron.down" : "chevron.right") {
            palette.toggleFolder(folder.id)
        }
        menu.add("Rename…", symbol: "pencil") {
            palette.presentFolderSheet(.rename(folder.id, folder.name))
        }
        menu.addSeparator()
        menu.add("Delete Folder", symbol: "trash") {
            palette.deleteFolder(folder.id)
        }
        return menu
    }

    static func filterMenu(store: HistoryStore, palette: PaletteViewController) -> NSMenu {
        let menu = NSMenu()
        menu.autoenablesItems = false
        if store.activeCategory != nil || store.activeAppBundleId != nil || store.timeFilter.isActive {
            menu.add("Clear Filters", symbol: "xmark.circle") {
                palette.applyFilters(category: .some(nil), app: .some(nil), time: .any)
            }
            menu.addSeparator()
        }
        menu.addSubmenu("When", symbol: "calendar") { sub in
            buildWhenMenu(sub, store: store, palette: palette)
        }
        menu.addSubmenu("Type", symbol: "square.grid.2x2") { sub in
            sub.add("All Types", checked: store.activeCategory == nil) {
                palette.applyFilters(category: .some(nil))
            }
            sub.addSeparator()
            for category in ClipboardCategory.allCases {
                let item = sub.add(category.label, symbol: category.systemImage, checked: store.activeCategory == category) {
                    palette.applyFilters(category: .some(category))
                }
                item.badge = NSMenuItemBadge(count: store.count(for: category))
            }
        }
        menu.addSubmenu("App", symbol: "app.badge") { sub in
            sub.add("All Apps", checked: store.activeAppBundleId == nil) {
                palette.applyFilters(app: .some(nil))
            }
            let apps = store.availableApps
            if !apps.isEmpty { sub.addSeparator() }
            for app in apps {
                let item = sub.add(app.name, checked: store.activeAppBundleId == app.bundleId) {
                    palette.applyFilters(app: .some(app.bundleId))
                }
                item.badge = NSMenuItemBadge(count: app.count)
                if let icon = AppNames.icon(for: app.bundleId)?.copy() as? NSImage {
                    icon.size = NSSize(width: 16, height: 16)
                    item.image = icon
                }
            }
        }
        return menu
    }

    // MARK: When

    /// Presets with clip counts, the most recent days that have clips, and a
    /// calendar for any custom range.
    private static func buildWhenMenu(_ sub: NSMenu, store: HistoryStore, palette: PaletteViewController) {
        let calendar = Calendar.current
        let current = store.timeFilter
        // Count per calendar day once; every preset is then evaluated per day
        // instead of per clip, so the menu opens instantly on huge histories.
        var perDay: [Date: Int] = [:]
        for item in store.items {
            if let category = store.activeCategory, item.category != category { continue }
            if let app = store.activeAppBundleId, item.applicationBundleId != app { continue }
            perDay[calendar.startOfDay(for: item.lastCopiedAt), default: 0] += 1
        }
        func count(_ filter: HistoryTimeFilter) -> Int {
            perDay.reduce(0) { filter.contains($1.key) ? $0 + $1.value : $0 }
        }

        sub.add("Any Time", checked: !current.isActive) {
            palette.applyFilters(time: .any)
        }
        sub.addSeparator()
        for preset in HistoryTimeFilter.presets {
            let total = count(preset)
            let item = sub.add(preset.label, checked: current == preset) {
                palette.applyFilters(time: preset)
            }
            item.badge = NSMenuItemBadge(count: total)
            item.isEnabled = total > 0 || current == preset
        }

        // Individual days before yesterday that have clips.
        let earlier = perDay.keys
            .filter { !calendar.isDateInToday($0) && !calendar.isDateInYesterday($0) }
            .sorted(by: >)
            .prefix(7)
        if !earlier.isEmpty {
            sub.addSeparator()
            sub.addItem(.sectionHeader(title: "Recent Days"))
            for day in earlier {
                let filter = HistoryTimeFilter.spanning(day, to: day)
                let item = sub.add(HistoryTimeFilter.sectionTitle(for: day, calendar: calendar), checked: current == filter) {
                    palette.applyFilters(time: filter)
                }
                item.badge = NSMenuItemBadge(count: perDay[day] ?? 0)
            }
        }

        sub.addSeparator()
        let isCustom: Bool = {
            guard case .days = current else { return false }
            return !earlier.contains { HistoryTimeFilter.spanning($0, to: $0) == current }
        }()
        let customTitle = isCustom ? "Custom: \(current.label)" : "Custom Range"
        sub.addSubmenu(customTitle, symbol: "calendar.badge.clock") { rangeMenu in
            let item = NSMenuItem()
            item.view = DateRangeMenuView(range: store.selectableDateRange, current: current) { from, to in
                sub.supermenu?.cancelTracking()
                sub.cancelTracking()
                palette.applyFilters(time: .spanning(from, to: to))
            }
            rangeMenu.addItem(item)
        }
        if isCustom, let item = sub.items.last { item.state = .on }
    }
}

/// Calendar inside a menu: click a day, or drag across days, then Show.
final class DateRangeMenuView: NSView {
    private let picker = NSDatePicker()
    private let summary = NSTextField(labelWithString: "")
    private let onApply: (Date, Date) -> Void

    init(range: ClosedRange<Date>, current: HistoryTimeFilter, onApply: @escaping (Date, Date) -> Void) {
        self.onApply = onApply
        super.init(frame: .zero)

        let calendar = Calendar.current
        picker.datePickerStyle = .clockAndCalendar
        picker.datePickerElements = .yearMonthDay
        picker.datePickerMode = .range
        picker.isBezeled = false
        picker.isBordered = false
        picker.drawsBackground = false
        picker.focusRingType = .none
        picker.minDate = calendar.startOfDay(for: range.lowerBound)
        picker.maxDate = range.upperBound
        if case .days(let from, let to) = current {
            picker.dateValue = from
            picker.timeInterval = to.timeIntervalSince(from)
        } else {
            picker.dateValue = calendar.startOfDay(for: .now)
            picker.timeInterval = 0
        }
        picker.target = self
        picker.action = #selector(pickerChanged)
        picker.sizeToFit()

        summary.font = .systemFont(ofSize: 12)
        summary.textColor = .secondaryLabelColor
        summary.lineBreakMode = .byTruncatingTail

        let show = NSButton(title: "Show", target: self, action: #selector(apply))
        show.bezelStyle = .glass
        show.tintProminence = .primary
        show.keyEquivalent = "\r"
        show.controlSize = .small

        let width = max(picker.frame.width, 200) + 24
        let height = picker.frame.height + 48
        frame = NSRect(x: 0, y: 0, width: width, height: height)
        picker.setFrameOrigin(NSPoint(x: (width - picker.frame.width) / 2, y: 40))
        show.sizeToFit()
        show.setFrameOrigin(NSPoint(x: width - show.frame.width - 14, y: 8))
        summary.frame = NSRect(x: 14, y: 12, width: show.frame.minX - 22, height: 16)
        [picker, summary, show].forEach(addSubview)
        updateSummary()
    }

    required init?(coder: NSCoder) { fatalError() }

    private var selection: (Date, Date) {
        let calendar = Calendar.current
        let from = calendar.startOfDay(for: picker.dateValue)
        let to = calendar.startOfDay(for: picker.dateValue.addingTimeInterval(max(picker.timeInterval, 0)))
        return (from, to)
    }

    private func updateSummary() {
        let (from, to) = selection
        summary.stringValue = HistoryTimeFilter.spanning(from, to: to).label
    }

    @objc private func pickerChanged() { updateSummary() }

    @objc private func apply() {
        let (from, to) = selection
        onApply(from, to)
    }
}
