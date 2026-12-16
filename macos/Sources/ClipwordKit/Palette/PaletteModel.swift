import Defaults
import Foundation

public enum PaletteSource: String, CaseIterable {
    case history
    case bookmarks

    var other: PaletteSource { self == .history ? .bookmarks : .history }
}

/// Identity of a selectable row. Section headers and "Empty folder"
/// placeholders are not selectable and have no key.
struct EntryKey: Hashable {
    enum Kind: String {
        case history, bookmark, folder
    }

    let kind: Kind
    let id: UUID
}

/// One row of the palette list: a section header, a history clip, a bookmark,
/// a bookmark folder, or the placeholder under an expanded empty folder.
struct PaletteEntry {
    enum Kind: Equatable {
        case section, history, bookmark, folder, emptyFolder
    }

    let kind: Kind
    var title: String = ""
    var history: HistoryItem?
    var bookmark: BookmarkItem?
    var folderID: UUID?
    var count: Int = 0
    var collapsed = false
    var indented = false

    var key: EntryKey? {
        switch kind {
        case .history: history.map { EntryKey(kind: .history, id: $0.id) }
        case .bookmark: bookmark.map { EntryKey(kind: .bookmark, id: $0.id) }
        case .folder: folderID.map { EntryKey(kind: .folder, id: $0) }
        case .section, .emptyFolder: nil
        }
    }

    var isSelectable: Bool { key != nil }
}

/// How the selection is carried across a list rebuild.
enum SelectionPolicy: Equatable {
    /// Keep the selected row if it is still listed; otherwise select the row
    /// that took its slot. Used for filter changes and background updates.
    case follow
    /// After deleting or moving the selected row: keep the highlight in the
    /// same slot (the row below, else above) so another ⌘⌫ / arrow has a
    /// target. A history clip that merely moved (pin/unpin) is still followed.
    case keepSlot(previousKey: EntryKey?, previousPosition: Int?)
    /// Select the top row (new search query).
    case first
}

/// List state for the palette: builds the sectioned rows for the active source
/// (history or bookmarks), owns the per-source selection and the keyboard
/// navigation rules ported from the Flutter controller.
///
/// Everything here is O(1) per keystroke: positions of selectable rows are
/// indexed once per rebuild, so arrow-key navigation never scans the list.
@MainActor
final class PaletteModel {
    let store: HistoryStore

    private(set) var source: PaletteSource = .history
    private(set) var entries: [PaletteEntry] = []
    /// Entry indices of selectable rows, in display order.
    private(set) var selectableRows: [Int] = []
    private var positionByKey: [EntryKey: Int] = [:]
    private var selections: [PaletteSource: EntryKey] = [:]
    private(set) var collapsedFolderIDs: Set<UUID>
    /// True when the list (not the search field) drives the keyboard: the
    /// selected row is drawn with the accent fill instead of the idle gray.
    var listFocused = false
    /// Store revision the current entries were built from.
    private(set) var builtRevision = -1

    init(store: HistoryStore, collapsedFolderIDs: Set<UUID> = []) {
        self.store = store
        self.collapsedFolderIDs = collapsedFolderIDs
    }

    // MARK: Selection

    var selection: EntryKey? { selections[source] }

    /// Position of the selection among selectable rows.
    var selectedPosition: Int? {
        selection.flatMap { positionByKey[$0] }
    }

    /// Index of the selection in `entries`.
    var selectedEntryIndex: Int? {
        selectedPosition.map { selectableRows[$0] }
    }

    var selectedEntry: PaletteEntry? {
        selectedEntryIndex.map { entries[$0] }
    }

    func entryIndex(for key: EntryKey) -> Int? {
        positionByKey[key].map { selectableRows[$0] }
    }

    /// Selects the row at `entryIndex` (mouse click). Returns false for
    /// section headers / placeholders.
    @discardableResult
    func selectEntry(at entryIndex: Int) -> Bool {
        guard entries.indices.contains(entryIndex), let key = entries[entryIndex].key else { return false }
        selections[source] = key
        return true
    }

    func select(_ key: EntryKey) {
        guard positionByKey[key] != nil else { return }
        selections[source] = key
    }

    private func selectPosition(_ position: Int) {
        guard !selectableRows.isEmpty else {
            selections[source] = nil
            return
        }
        let clamped = min(max(position, 0), selectableRows.count - 1)
        selections[source] = entries[selectableRows[clamped]].key
    }

    // MARK: Navigation

    /// Moves the selection by `delta` selectable rows (clamped). With no
    /// selection, ↓ starts at the top and ↑ at the bottom. Returns the entry
    /// index now selected.
    @discardableResult
    func move(by delta: Int) -> Int? {
        guard !selectableRows.isEmpty else { return nil }
        let target: Int
        if let current = selectedPosition {
            target = current + delta
        } else {
            target = delta > 0 ? 0 : selectableRows.count - 1
        }
        selectPosition(target)
        listFocused = true
        return selectedEntryIndex
    }

    @discardableResult
    func moveToStart() -> Int? {
        guard !selectableRows.isEmpty else { return nil }
        selectPosition(0)
        listFocused = true
        return selectedEntryIndex
    }

    @discardableResult
    func moveToEnd() -> Int? {
        guard !selectableRows.isEmpty else { return nil }
        selectPosition(selectableRows.count - 1)
        listFocused = true
        return selectedEntryIndex
    }

    // MARK: Source & folders

    func setSource(_ newSource: PaletteSource) {
        guard newSource != source else { return }
        source = newSource
        rebuild(policy: .follow)
    }

    func isCollapsed(_ folderID: UUID) -> Bool {
        collapsedFolderIDs.contains(folderID)
    }

    func toggleFolder(_ folderID: UUID) {
        if collapsedFolderIDs.contains(folderID) {
            collapsedFolderIDs.remove(folderID)
        } else {
            collapsedFolderIDs.insert(folderID)
        }
        persistCollapsedFolders()
        rebuild(policy: .follow)
    }

    /// Drops collapsed ids for folders that no longer exist.
    private func pruneCollapsedFolders() {
        guard !collapsedFolderIDs.isEmpty else { return }
        let live = Set(store.folders.map(\.id))
        let pruned = collapsedFolderIDs.intersection(live)
        if pruned != collapsedFolderIDs, !store.folders.isEmpty {
            collapsedFolderIDs = pruned
            persistCollapsedFolders()
        }
    }

    private func persistCollapsedFolders() {
        Defaults[.collapsedFolderIDs] = collapsedFolderIDs.map(\.uuidString).sorted()
    }

    // MARK: Mutations

    /// Runs a store mutation that may remove or move the selected row, then
    /// rebuilds keeping the selection in the same slot.
    func mutate(_ body: () -> Void) {
        let previousKey = selection
        let previousPosition = selectedPosition
        body()
        rebuild(policy: .keepSlot(previousKey: previousKey, previousPosition: previousPosition))
    }

    // MARK: Build

    func rebuild(policy: SelectionPolicy = .follow) {
        let previousPosition = selectedPosition
        builtRevision = store.listRevision
        switch source {
        case .history:
            entries = buildHistoryEntries()
        case .bookmarks:
            pruneCollapsedFolders()
            entries = buildBookmarkEntries()
        }
        selectableRows.removeAll(keepingCapacity: true)
        positionByKey.removeAll(keepingCapacity: true)
        selectableRows.reserveCapacity(entries.count)
        for (index, entry) in entries.enumerated() {
            guard let key = entry.key else { continue }
            positionByKey[key] = selectableRows.count
            selectableRows.append(index)
        }
        resolveSelection(policy: policy, previousPosition: previousPosition)
    }

    private func resolveSelection(policy: SelectionPolicy, previousPosition: Int?) {
        guard !selectableRows.isEmpty else {
            selections[source] = nil
            return
        }
        switch policy {
        case .first:
            selectPosition(0)
        case .follow:
            if let current = selection, positionByKey[current] != nil { return }
            selectPosition(previousPosition ?? 0)
        case .keepSlot(let previousKey, let slot):
            if let previousKey, let newPosition = positionByKey[previousKey] {
                let movedFar = slot.map { abs(newPosition - $0) > 1 } ?? false
                if !movedFar || previousKey.kind == .history {
                    selections[source] = previousKey
                    return
                }
            } else if slot == nil {
                if let current = selection, positionByKey[current] != nil { return }
                selectPosition(0)
                return
            }
            var target = min(max(slot ?? 0, 0), selectableRows.count - 1)
            if entries[selectableRows[target]].key == previousKey {
                // The moved row landed back in its own slot — take a neighbor.
                if target + 1 < selectableRows.count {
                    target += 1
                } else if target > 0 {
                    target -= 1
                }
            }
            selectPosition(target)
        }
    }

    private func buildHistoryEntries() -> [PaletteEntry] {
        let items = store.displayedItems
        let extractPins = !store.timeFilter.isActive
        let calendar = Calendar.current

        var pinned: [HistoryItem] = []
        var dayOrder: [Date] = []
        var buckets: [Date: [HistoryItem]] = [:]
        // Items are mostly sorted by date, so consecutive rows share a day:
        // remembering the current day's range avoids a Calendar call per row.
        var dayStart = Date.distantFuture
        var dayEnd = Date.distantPast

        for item in items {
            if extractPins && item.isPinned {
                pinned.append(item)
                continue
            }
            let date = item.lastCopiedAt
            if date < dayStart || date >= dayEnd {
                dayStart = calendar.startOfDay(for: date)
                dayEnd = calendar.date(byAdding: .day, value: 1, to: dayStart) ?? dayStart.addingTimeInterval(86_400)
            }
            if buckets[dayStart] == nil {
                buckets[dayStart] = []
                dayOrder.append(dayStart)
            }
            buckets[dayStart, default: []].append(item)
        }

        var result: [PaletteEntry] = []
        result.reserveCapacity(items.count + dayOrder.count + 1)
        if !pinned.isEmpty {
            result.append(PaletteEntry(kind: .section, title: "Pinned"))
            for item in pinned {
                result.append(PaletteEntry(kind: .history, history: item))
            }
        }
        dayOrder.sort(by: >)
        for day in dayOrder {
            result.append(PaletteEntry(kind: .section, title: HistoryTimeFilter.sectionTitle(for: day, calendar: calendar)))
            for item in buckets[day] ?? [] {
                result.append(PaletteEntry(kind: .history, history: item))
            }
        }
        return result
    }

    /// Bookmarks honor the Type and App filters and the search query (the
    /// time filter only applies to history, as before).
    func filteredBookmarks() -> [BookmarkItem] {
        let query = store.searchQuery.trimmingCharacters(in: .whitespaces)
        let category = store.activeCategory
        let app = store.activeAppBundleId
        return store.bookmarks.filter { item in
            if let category, item.category != category { return false }
            if let app, (item.applicationBundleId ?? "unknown") != app { return false }
            if !query.isEmpty {
                let inTitle = item.title?.localizedCaseInsensitiveContains(query) ?? false
                let inText = item.plainText?.localizedCaseInsensitiveContains(query) ?? false
                return inTitle || inText
            }
            return true
        }
    }

    private func buildBookmarkEntries() -> [PaletteEntry] {
        let items = filteredBookmarks()
        let folders = store.folders
        guard !folders.isEmpty else {
            return items.map { PaletteEntry(kind: .bookmark, bookmark: $0) }
        }
        var byFolder: [UUID: [BookmarkItem]] = [:]
        var unfiled: [BookmarkItem] = []
        for item in items {
            if let folderID = item.folder?.id {
                byFolder[folderID, default: []].append(item)
            } else {
                unfiled.append(item)
            }
        }
        var result: [PaletteEntry] = []
        for folder in folders {
            let children = byFolder[folder.id] ?? []
            let collapsed = collapsedFolderIDs.contains(folder.id)
            result.append(PaletteEntry(
                kind: .folder,
                title: folder.name,
                folderID: folder.id,
                count: children.count,
                collapsed: collapsed
            ))
            guard !collapsed else { continue }
            if children.isEmpty {
                result.append(PaletteEntry(kind: .emptyFolder, folderID: folder.id, indented: true))
            } else {
                for item in children {
                    result.append(PaletteEntry(kind: .bookmark, bookmark: item, indented: true))
                }
            }
        }
        if !unfiled.isEmpty {
            result.append(PaletteEntry(kind: .section, title: "Unfiled"))
            for item in unfiled {
                result.append(PaletteEntry(kind: .bookmark, bookmark: item))
            }
        }
        return result
    }

    /// True when the source has nothing at all to show (drives the empty state).
    var isEmpty: Bool {
        entries.allSatisfy { $0.kind == .section }
    }
}
