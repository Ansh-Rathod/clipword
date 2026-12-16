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
            let options: [(String, HistoryTimeFilter)] = [
                ("Any time", .any),
                ("Today", .today),
                ("Yesterday", .yesterday),
                ("Last 7 days", .last7Days),
                ("This month", .thisMonth),
            ]
            for (index, option) in options.enumerated() {
                if index == 1 { sub.addSeparator() }
                sub.add(option.0, checked: store.timeFilter == option.1) {
                    palette.applyFilters(time: option.1)
                }
            }
        }
        menu.addSubmenu("Type", symbol: "square.grid.2x2") { sub in
            sub.add("All Types", checked: store.activeCategory == nil) {
                palette.applyFilters(category: .some(nil))
            }
            sub.addSeparator()
            for category in ClipboardCategory.allCases {
                sub.add(category.label, symbol: category.systemImage, checked: store.activeCategory == category) {
                    palette.applyFilters(category: .some(category))
                }
            }
        }
        menu.addSubmenu("App", symbol: "app.badge") { sub in
            sub.add("All Apps", checked: store.activeAppBundleId == nil) {
                palette.applyFilters(app: .some(nil))
            }
            let apps = store.availableApps
            if !apps.isEmpty { sub.addSeparator() }
            for app in apps {
                let item = sub.add("\(app.name) (\(app.count))", checked: store.activeAppBundleId == app.bundleId) {
                    palette.applyFilters(app: .some(app.bundleId))
                }
                if let icon = AppNames.icon(for: app.bundleId)?.copy() as? NSImage {
                    icon.size = NSSize(width: 16, height: 16)
                    item.image = icon
                }
            }
        }
        return menu
    }
}
