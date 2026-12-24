namespace Clipword.Core;

public enum PaletteSource { History, Bookmarks }

public enum EntryKind { Section, History, Bookmark, Folder, EmptyFolder }

/// <summary>Identity of a selectable row. Section headers and "Empty folder" rows have none.</summary>
public readonly record struct EntryKey(EntryKind Kind, string Id);

/// <summary>One row of the palette list: a section header, a clip, a bookmark, a folder, or the placeholder under an expanded empty folder.</summary>
public sealed class PaletteEntry
{
    public EntryKind Kind { get; init; }
    public string Title { get; init; } = "";
    public HistoryItem? History { get; init; }
    public BookmarkItem? Bookmark { get; init; }
    public string? FolderId { get; init; }
    public int Count { get; init; }
    public bool Collapsed { get; init; }
    public bool Indented { get; init; }

    public EntryKey? Key => Kind switch
    {
        EntryKind.History when History is not null => new EntryKey(EntryKind.History, History.Id),
        EntryKind.Bookmark when Bookmark is not null => new EntryKey(EntryKind.Bookmark, Bookmark.Id),
        EntryKind.Folder when FolderId is not null => new EntryKey(EntryKind.Folder, FolderId),
        _ => null,
    };

    public bool IsSelectable => Key is not null;

    /// <summary>The clip behind a history or bookmark row.</summary>
    public ClipBase? Clip => (ClipBase?)History ?? Bookmark;
}

public enum SelectionPolicyKind { Follow, KeepSlot, First }

/// <summary>How the selection is carried across a rebuild (see the Mac <c>SelectionPolicy</c>).</summary>
public readonly record struct SelectionPolicy(SelectionPolicyKind Kind, EntryKey? PreviousKey = null, int? PreviousPosition = null)
{
    /// <summary>Keep the selected row if still listed; otherwise the row that took its slot.</summary>
    public static readonly SelectionPolicy Follow = new(SelectionPolicyKind.Follow);
    /// <summary>Select the top row (new search query).</summary>
    public static readonly SelectionPolicy First = new(SelectionPolicyKind.First);
    /// <summary>After deleting or moving the selected row: keep the highlight in the same slot. A clip that merely moved (pin) is followed.</summary>
    public static SelectionPolicy KeepSlot(EntryKey? key, int? position) => new(SelectionPolicyKind.KeepSlot, key, position);
}

/// <summary>
/// Port of <c>PaletteModel</c>: builds the sectioned rows for history or
/// bookmarks, owns each source's selection and the navigation rules. Every
/// keystroke is O(1): selectable row positions are indexed once per rebuild.
/// </summary>
public sealed class PaletteModel
{
    private readonly HistoryStore _store;
    private readonly Prefs _prefs;
    private readonly Func<DateTime> _now;

    public PaletteSource Source { get; private set; } = PaletteSource.History;
    public List<PaletteEntry> Entries { get; private set; } = [];
    /// <summary>Entry indices of selectable rows, in display order.</summary>
    public List<int> SelectableRows { get; } = [];
    private readonly Dictionary<EntryKey, int> _positionByKey = [];
    private readonly Dictionary<PaletteSource, EntryKey> _selections = [];
    private readonly HashSet<string> _collapsed;

    /// <summary>True when the list (not the search box) drives the keyboard: the selected row uses the accent fill.</summary>
    public bool ListFocused { get; set; }

    /// <summary>Store revision the current entries were built from.</summary>
    public int BuiltRevision { get; private set; } = -1;

    public PaletteModel(HistoryStore store, Prefs prefs, Func<DateTime>? now = null)
    {
        _store = store;
        _prefs = prefs;
        _now = now ?? (() => DateTime.Now);
        _collapsed = new HashSet<string>(prefs.CollapsedFolderIDs, StringComparer.OrdinalIgnoreCase);
    }

    // MARK: Selection

    public EntryKey? Selection => _selections.TryGetValue(Source, out var key) ? key : null;

    public int? SelectedPosition => Selection is { } key && _positionByKey.TryGetValue(key, out var p) ? p : null;

    public int? SelectedEntryIndex => SelectedPosition is { } p ? SelectableRows[p] : null;

    public PaletteEntry? SelectedEntry => SelectedEntryIndex is { } i ? Entries[i] : null;

    public int? EntryIndex(EntryKey key) => _positionByKey.TryGetValue(key, out var p) ? SelectableRows[p] : null;

    /// <summary>Selects the row at an entry index (mouse). False for headers and placeholders.</summary>
    public bool SelectEntry(int entryIndex)
    {
        if (entryIndex < 0 || entryIndex >= Entries.Count || Entries[entryIndex].Key is not { } key) return false;
        _selections[Source] = key;
        return true;
    }

    public void Select(EntryKey key)
    {
        if (_positionByKey.ContainsKey(key)) _selections[Source] = key;
    }

    private void SelectPosition(int position)
    {
        if (SelectableRows.Count == 0)
        {
            _selections.Remove(Source);
            return;
        }
        var clamped = Math.Clamp(position, 0, SelectableRows.Count - 1);
        _selections[Source] = Entries[SelectableRows[clamped]].Key!.Value;
    }

    // MARK: Navigation

    /// <summary>Moves by <paramref name="delta"/> selectable rows, clamped. With no selection, ↓ starts at the top and ↑ at the bottom.</summary>
    public int? Move(int delta)
    {
        if (SelectableRows.Count == 0) return null;
        var target = SelectedPosition is { } current ? current + delta : delta > 0 ? 0 : SelectableRows.Count - 1;
        SelectPosition(target);
        ListFocused = true;
        return SelectedEntryIndex;
    }

    public int? MoveToStart()
    {
        if (SelectableRows.Count == 0) return null;
        SelectPosition(0);
        ListFocused = true;
        return SelectedEntryIndex;
    }

    public int? MoveToEnd()
    {
        if (SelectableRows.Count == 0) return null;
        SelectPosition(SelectableRows.Count - 1);
        ListFocused = true;
        return SelectedEntryIndex;
    }

    // MARK: Source & folders

    public void SetSource(PaletteSource source)
    {
        if (source == Source) return;
        Source = source;
        Rebuild(SelectionPolicy.Follow);
    }

    public bool IsCollapsed(string folderId) => _collapsed.Contains(folderId);

    public void ToggleFolder(string folderId)
    {
        if (!_collapsed.Remove(folderId)) _collapsed.Add(folderId);
        PersistCollapsed();
        Rebuild(SelectionPolicy.Follow);
    }

    private void PruneCollapsed()
    {
        if (_collapsed.Count == 0 || _store.Folders.Count == 0) return;
        var live = new HashSet<string>(_store.Folders.Select(f => f.Id), StringComparer.OrdinalIgnoreCase);
        if (_collapsed.RemoveWhere(id => !live.Contains(id)) > 0) PersistCollapsed();
    }

    private void PersistCollapsed() => _prefs.CollapsedFolderIDs = _collapsed.Order(StringComparer.Ordinal).ToList();

    // MARK: Mutations

    /// <summary>Runs a store change that may remove or move the selected row, then rebuilds keeping the selection in its slot.</summary>
    public void Mutate(Action body)
    {
        var key = Selection;
        var position = SelectedPosition;
        body();
        Rebuild(SelectionPolicy.KeepSlot(key, position));
    }

    // MARK: Build

    public void Rebuild(SelectionPolicy policy)
    {
        var previousPosition = SelectedPosition;
        BuiltRevision = _store.ListRevision;
        if (Source == PaletteSource.History)
        {
            Entries = BuildHistoryEntries();
        }
        else
        {
            PruneCollapsed();
            Entries = BuildBookmarkEntries();
        }
        SelectableRows.Clear();
        _positionByKey.Clear();
        SelectableRows.Capacity = Math.Max(SelectableRows.Capacity, Entries.Count);
        for (var i = 0; i < Entries.Count; i++)
        {
            if (Entries[i].Key is not { } key) continue;
            _positionByKey[key] = SelectableRows.Count;
            SelectableRows.Add(i);
        }
        ResolveSelection(policy, previousPosition);
    }

    private void ResolveSelection(SelectionPolicy policy, int? previousPosition)
    {
        if (SelectableRows.Count == 0)
        {
            _selections.Remove(Source);
            return;
        }
        switch (policy.Kind)
        {
            case SelectionPolicyKind.First:
                SelectPosition(0);
                return;
            case SelectionPolicyKind.Follow:
                if (Selection is { } current && _positionByKey.ContainsKey(current)) return;
                SelectPosition(previousPosition ?? 0);
                return;
        }

        var previousKey = policy.PreviousKey;
        var slot = policy.PreviousPosition;
        if (previousKey is { } prev && _positionByKey.TryGetValue(prev, out var newPosition))
        {
            var movedFar = slot is { } s && Math.Abs(newPosition - s) > 1;
            if (!movedFar || prev.Kind == EntryKind.History)
            {
                _selections[Source] = prev;
                return;
            }
        }
        else if (slot is null)
        {
            if (Selection is { } current && _positionByKey.ContainsKey(current)) return;
            SelectPosition(0);
            return;
        }
        var target = Math.Clamp(slot ?? 0, 0, SelectableRows.Count - 1);
        if (Entries[SelectableRows[target]].Key == previousKey)
        {
            // The moved row landed back in its own slot: take a neighbour.
            if (target + 1 < SelectableRows.Count) target++;
            else if (target > 0) target--;
        }
        SelectPosition(target);
    }

    private List<PaletteEntry> BuildHistoryEntries()
    {
        var items = _store.DisplayedItems;
        var extractPins = !_store.TimeFilter.IsActive;
        var pinned = new List<HistoryItem>();
        var dayOrder = new List<DateTime>();
        var buckets = new Dictionary<DateTime, List<HistoryItem>>();
        foreach (var item in items)
        {
            if (extractPins && item.IsPinned)
            {
                pinned.Add(item);
                continue;
            }
            var day = item.LastCopiedAt.Date;
            if (!buckets.TryGetValue(day, out var bucket))
            {
                bucket = [];
                buckets[day] = bucket;
                dayOrder.Add(day);
            }
            bucket.Add(item);
        }

        var result = new List<PaletteEntry>(items.Count + dayOrder.Count + 1);
        if (pinned.Count > 0)
        {
            result.Add(new PaletteEntry { Kind = EntryKind.Section, Title = "Pinned" });
            foreach (var item in pinned) result.Add(new PaletteEntry { Kind = EntryKind.History, History = item });
        }
        dayOrder.Sort((a, b) => b.CompareTo(a));
        var now = _now();
        foreach (var day in dayOrder)
        {
            result.Add(new PaletteEntry { Kind = EntryKind.Section, Title = TimeFilter.SectionTitle(day, now) });
            foreach (var item in buckets[day]) result.Add(new PaletteEntry { Kind = EntryKind.History, History = item });
        }
        return result;
    }

    /// <summary>Bookmarks honour the Type and App filters and the search query (the When filter only applies to history).</summary>
    public List<BookmarkItem> FilteredBookmarks()
    {
        var query = _store.SearchQuery.Trim();
        var category = _store.ActiveCategory;
        var app = _store.ActiveAppId;
        return _store.Bookmarks.FindAll(item =>
        {
            if (category is not null && item.Category != category) return false;
            if (app is not null && (item.AppId ?? "unknown") != app) return false;
            if (query.Length > 0)
            {
                return (item.Title?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false)
                    || (item.PlainText?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false);
            }
            return true;
        });
    }

    private List<PaletteEntry> BuildBookmarkEntries()
    {
        var items = FilteredBookmarks();
        var folders = _store.Folders;
        if (folders.Count == 0)
            return items.Select(b => new PaletteEntry { Kind = EntryKind.Bookmark, Bookmark = b }).ToList();

        var byFolder = new Dictionary<string, List<BookmarkItem>>(StringComparer.OrdinalIgnoreCase);
        var unfiled = new List<BookmarkItem>();
        var folderIds = new HashSet<string>(folders.Select(f => f.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (item.FolderId is { } id && folderIds.Contains(id))
            {
                if (!byFolder.TryGetValue(id, out var list)) byFolder[id] = list = [];
                list.Add(item);
            }
            else
            {
                unfiled.Add(item);
            }
        }
        var result = new List<PaletteEntry>();
        foreach (var folder in folders)
        {
            var children = byFolder.GetValueOrDefault(folder.Id) ?? [];
            var collapsed = _collapsed.Contains(folder.Id);
            result.Add(new PaletteEntry { Kind = EntryKind.Folder, Title = folder.Name, FolderId = folder.Id, Count = children.Count, Collapsed = collapsed });
            if (collapsed) continue;
            if (children.Count == 0)
            {
                result.Add(new PaletteEntry { Kind = EntryKind.EmptyFolder, FolderId = folder.Id, Indented = true });
            }
            else
            {
                foreach (var item in children) result.Add(new PaletteEntry { Kind = EntryKind.Bookmark, Bookmark = item, Indented = true });
            }
        }
        if (unfiled.Count > 0)
        {
            result.Add(new PaletteEntry { Kind = EntryKind.Section, Title = "Unfiled" });
            foreach (var item in unfiled) result.Add(new PaletteEntry { Kind = EntryKind.Bookmark, Bookmark = item });
        }
        return result;
    }

    /// <summary>True when the source has nothing to show (drives the empty state).</summary>
    public bool IsEmpty => Entries.TrueForAll(e => e.Kind == EntryKind.Section);
}
