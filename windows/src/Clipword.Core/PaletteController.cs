namespace Clipword.Core;

public enum PaletteAction { Copy, Paste, AddToStack, Edit, ToggleBookmark, TogglePin, Delete }

/// <summary>
/// Port of <c>PaletteViewController</c>'s logic: the single entry point for
/// every key press, search scheduling, filters, the detail pane and actions.
/// It drives an <see cref="IPaletteView"/> and never touches WinUI, so the
/// tests run it headless with synthesized keys.
/// </summary>
public sealed class PaletteController
{
    public HistoryStore Store { get; }
    public PaletteModel Model { get; }
    private readonly Prefs _prefs;
    private readonly IUiDispatcher _ui;
    private IPaletteView _view = null!;

    // Host hooks
    public Action? OnHide { get; set; }
    public Action? OnShowSettings { get; set; }
    public Action? OnQuit { get; set; }
    /// <summary>The open-Clipword shortcut pressed while the palette is in front.</summary>
    public Action? OnOpenShortcut { get; set; }
    public Func<string?, string> AppName { get; set; } = id => id ?? "Unknown";
    public Hotkey? OpenShortcut { get; set; }

    /// <summary>Delay before the full detail (image decode, activity, link preview) loads, so holding an arrow key never decodes rows it passes through.</summary>
    public static readonly TimeSpan DetailDelay = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan SearchDebounce = TimeSpan.FromMilliseconds(35);

    private readonly Dictionary<PaletteSource, double> _scrollOffsets = [];
    private bool _rebuildScheduled;
    private SelectionPolicy? _nextRebuildPolicy;
    private int _searchGeneration;
    private CancellationTokenSource? _searchCts;
    private IDisposable? _searchDelay;
    private string _lastSearchedQuery = "";
    public int DetailGeneration { get; private set; }
    private IDisposable? _detailWork;
    private Action? _detailAction;
    private EntryKey? _displayedDetailKey;
    private string _footerSignature = "";
    private IDisposable? _actedClear;

    /// <summary>Fires after each search commit (tests).</summary>
    public event Action? SearchFinished;

    public PaletteController(HistoryStore store, Prefs prefs, IUiDispatcher ui, Func<DateTime>? now = null)
    {
        Store = store;
        _prefs = prefs;
        _ui = ui;
        Model = new PaletteModel(store, prefs, now);
        store.ListChanged += StoreDidChange;
        store.ActionPublished += e => PresentAction(e.Kind, e.ItemId);
        store.DeferredSearch = ScheduleSearch;
        _lastSearchedQuery = store.SearchQuery;
    }

    public void Attach(IPaletteView view)
    {
        _view = view;
        Model.Rebuild(SelectionPolicy.Follow);
        _view.ReloadList();
        RefreshChrome();
        SelectionDidChange();
    }

    // MARK: Lifecycle

    public void PaletteWillShow()
    {
        Log.Debug("palette.lifecycle", "palette preparing to show", ("source", Model.Source.ToString()), ("entries", Model.Entries.Count), ("items", Store.Items.Count), ("bookmarks", Store.Bookmarks.Count));
        if (Model.BuiltRevision != Store.ListRevision) RebuildNow(SelectionPolicy.Follow);
        Model.ListFocused = false;
        _view.RefreshHighlight();
        RefreshChrome();
        _view.FocusSearch(selectAll: false);
        if (Model.SelectedEntryIndex is { } row && !_view.IsRowFullyVisible(row)) _view.Reveal(row, movingUp: false);
    }

    public void PaletteDidHide() => _view.DismissSheet();

    // MARK: Focus

    /// <summary>Typing or clicking in the search box: the selected row goes back to the idle highlight.</summary>
    public void SetSearchActive()
    {
        if (!Model.ListFocused) return;
        Model.ListFocused = false;
        _view.RefreshHighlight();
    }

    public void FocusList()
    {
        if (Model.ListFocused) return;
        Model.ListFocused = true;
        _view.RefreshHighlight();
    }

    // MARK: Keyboard

    /// <summary>Handles a key press anywhere in the palette. Returns true when consumed; false lets the focused control (the search box) have it.</summary>
    public bool HandleKeyDown(Key key, int virtualKey, Mods mods)
    {
        mods &= Mods.Ctrl | Mods.Alt | Mods.Shift;

        if (_view.SheetOpen)
        {
            // The sheet handles Esc / Enter itself.
            if (mods == Mods.Ctrl)
            {
                switch (key)
                {
                    case Key.W: OnHide?.Invoke(); return true;
                    case Key.Q: OnQuit?.Invoke(); return true;
                    case Key.Comma: OnShowSettings?.Invoke(); return true;
                }
            }
            return false;
        }

        if (OpenShortcut is { } shortcut && shortcut.Matches(virtualKey, mods))
        {
            OnOpenShortcut?.Invoke();
            return true;
        }

        var plainOrShift = (mods & (Mods.Ctrl | Mods.Alt)) == 0;
        switch (key)
        {
            case Key.Down when plainOrShift: Move(1); return true;
            case Key.Up when plainOrShift: Move(-1); return true;
            case Key.PageDown when plainOrShift: Move(8); return true;
            case Key.PageUp when plainOrShift: Move(-8); return true;
            case Key.Home when plainOrShift: MoveToStart(); return true;
            case Key.End when plainOrShift: MoveToEnd(); return true;
            case Key.Enter:
                switch (mods)
                {
                    case Mods.None: ActivatePrimary(); return true;
                    case Mods.Ctrl: ActivatePrimary(secondary: true); return true;
                    case Mods.Shift: ActivatePrimary(withoutFormatting: true); return true;
                    case Mods.Ctrl | Mods.Shift: ActivatePrimary(secondary: true, withoutFormatting: true); return true;
                    default: return false;
                }
            case Key.Escape when mods == Mods.None: Escape(); return true;
            case Key.Back when mods == Mods.Ctrl:
            case Key.Delete when mods == Mods.Ctrl:
                PerformOnSelection(PaletteAction.Delete); return true;
            case Key.Tab: return true;
        }

        if (mods == Mods.Ctrl)
        {
            switch (key)
            {
                case Key.B: ToggleSource(); return true;
                case Key.K: ShowActionsMenu(); return true;
                case Key.Slash: _view.FocusSearch(false); SetSearchActive(); return true;
                case Key.E: PerformOnSelection(PaletteAction.Edit); return true;
                case Key.Comma: OnShowSettings?.Invoke(); return true;
                case Key.W: OnHide?.Invoke(); return true;
                case Key.Q: OnQuit?.Invoke(); return true;
                case Key.C:
                    if (!Model.ListFocused && _view.SearchHasFocus && _view.SearchHasSelectedText) return false; // copy the selected query text
                    PerformOnSelection(PaletteAction.Copy);
                    return true;
                case Key.A:
                    SetSearchActive();
                    _view.FocusSearch(selectAll: true);
                    return true;
                case Key.X or Key.V or Key.Z:
                    SetSearchActive();
                    _view.FocusSearch(false);
                    return false; // the search box handles cut / paste / undo
                default:
                    return false;
            }
        }
        if (mods == (Mods.Ctrl | Mods.Shift))
        {
            switch (key)
            {
                case Key.V: PerformOnSelection(PaletteAction.AddToStack); return true;
                case Key.Z: _view.FocusSearch(false); return false;
                default: return false;
            }
        }
        if (mods == Mods.Alt)
        {
            switch (key)
            {
                case Key.B: PerformOnSelection(PaletteAction.ToggleBookmark); return true;
                case Key.P: PerformOnSelection(PaletteAction.TogglePin); return true;
            }
        }
        // Anything else is typing: make sure it lands in the search box.
        if ((mods & Mods.Ctrl) == 0 && !_view.SearchHasFocus) _view.FocusSearch(false);
        return false;
    }

    /// <summary>Esc: close sheet → clear search → clear date filter → hide.</summary>
    public void Escape()
    {
        if (_view.SheetOpen)
        {
            _view.DismissSheet();
            return;
        }
        if (_view.SearchText.Length > 0) SetQuery("");
        else if (Store.TimeFilter.IsActive) ApplyFilters(time: TimeFilter.Any);
        else OnHide?.Invoke();
    }

    // MARK: Navigation

    public void Move(int delta)
    {
        if (_view.SheetOpen) return;
        // If the selection was scrolled out of view, the first press only brings it back.
        if (Model.SelectedEntryIndex is { } current && !_view.IsRowFullyVisible(current))
        {
            FocusList();
            _view.Reveal(current, movingUp: delta < 0);
            return;
        }
        var previous = Model.Selection;
        Model.Move(delta);
        _view.RefreshHighlight();
        if (Model.SelectedEntryIndex is { } row) _view.Reveal(row, movingUp: delta < 0);
        if (Model.Selection != previous) SelectionDidChange();
    }

    public void MoveToStart()
    {
        if (_view.SheetOpen) return;
        var previous = Model.Selection;
        Model.MoveToStart();
        _view.RefreshHighlight();
        _view.ScrollToTop();
        if (Model.Selection != previous) SelectionDidChange();
    }

    public void MoveToEnd()
    {
        if (_view.SheetOpen) return;
        var previous = Model.Selection;
        Model.MoveToEnd();
        _view.RefreshHighlight();
        _view.ScrollToEnd();
        if (Model.Selection != previous) SelectionDidChange();
    }

    /// <summary>Mouse click on a row (double click activates).</summary>
    public void ClickRow(int entryIndex, bool doubleClick)
    {
        if (_view.SheetOpen || !Model.SelectEntry(entryIndex)) return;
        Model.ListFocused = true;
        _view.RefreshHighlight();
        SelectionDidChange();
        if (doubleClick) ActivatePrimary();
    }

    // MARK: Source

    public void ToggleSource() => SetSource(Model.Source == PaletteSource.History ? PaletteSource.Bookmarks : PaletteSource.History);

    public void SetSource(PaletteSource source)
    {
        if (source == Model.Source || _view.SheetOpen) return;
        Log.Debug("palette.source", "palette source changed", ("source", source.ToString()));
        _scrollOffsets[Model.Source] = _view.ScrollOffset;
        Model.SetSource(source);
        _view.ReloadList();
        _view.ScrollOffset = _scrollOffsets.GetValueOrDefault(source);
        RefreshChrome();
        SelectionDidChange();
    }

    // MARK: Search & filters

    /// <summary>The search box text changed (typing).</summary>
    public void SearchTextChanged(string text)
    {
        SetSearchActive();
        QueryChanged(text);
    }

    /// <summary>Sets the query programmatically (Esc clears it).</summary>
    public void SetQuery(string query)
    {
        _view.SearchText = query;
        QueryChanged(query);
    }

    private void QueryChanged(string query)
    {
        if (query == Store.SearchQuery) return;
        Store.SearchQuery = query;
        if (Model.Source == PaletteSource.Bookmarks) RebuildNow(SelectionPolicy.First);
        ScheduleSearch();
    }

    /// <summary>Coalesced, off-thread text search over the filtered history. Each keystroke supersedes the previous run; only the latest commits.</summary>
    public void ScheduleSearch()
    {
        var generation = ++_searchGeneration;
        _searchCts?.Cancel();
        _searchDelay?.Dispose();
        var cts = _searchCts = new CancellationTokenSource();
        var query = Store.SearchQuery;

        Log.Debug("palette.search", "search scheduled", ("queryChars", query.Length), ("source", Model.Source.ToString()), ("generation", generation));
        void Run()
        {
            if (cts.IsCancellationRequested || generation != _searchGeneration) return;
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var baseItems = Store.FilteredBeforeSearch();
            if (query.Length == 0)
            {
                Commit(baseItems, baseItems.Count, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                return;
            }
            var texts = new SearchService.Text[baseItems.Count];
            for (var i = 0; i < texts.Length; i++) texts[i] = new SearchService.Text(baseItems[i].PlainText, baseItems[i].Title);
            var mode = _prefs.SearchMode;
            _ui.Background(token => SearchService.SearchIndices(query, mode, texts, token), indices =>
            {
                if (generation != _searchGeneration) return;
                var result = new List<HistoryItem>(indices.Length);
                foreach (var i in indices) result.Add(baseItems[i]);
                Commit(result, baseItems.Count, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }, cts.Token);
        }

        void Commit(List<HistoryItem> result, int baseCount, double durationMs)
        {
            Log.Debug("palette.search", "search committed",
                ("queryChars", query.Length), ("mode", _prefs.SearchMode.ToString()), ("baseItems", baseCount), ("results", result.Count),
                ("durationMs", durationMs), ("generation", generation));
            if (query != _lastSearchedQuery)
            {
                _lastSearchedQuery = query;
                if (Model.Source == PaletteSource.History) _nextRebuildPolicy = SelectionPolicy.First;
            }
            Store.CommitFilteredItems(result);
            SearchFinished?.Invoke();
        }

        if (query.Length > 0) _searchDelay = _ui.Delay(SearchDebounce, Run);
        else _ui.Post(Run);
    }

    /// <summary>Changes the Type / App / When filters. <paramref name="setCategory"/> / <paramref name="setApp"/> say whether that filter changes (null clears it).</summary>
    public void ApplyFilters(bool setCategory = false, Category? category = null, bool setApp = false, string? app = null, TimeFilter? time = null)
    {
        Log.Debug("palette.filter", "filters changed",
            ("category", setCategory ? category?.Raw() ?? "any" : "unchanged"),
            ("app", setApp ? LogMeta.App(app) ?? "any" : "unchanged"),
            ("time", time?.Label ?? "unchanged"));
        if (setCategory) Store.ActiveCategory = category;
        if (setApp) Store.ActiveAppId = app;
        if (time is { } t) Store.TimeFilter = t;
        Store.ApplyFilters();
        if (Model.Source == PaletteSource.Bookmarks) RebuildNow(SelectionPolicy.Follow);
        RefreshChrome();
    }

    public void ClearFilters() => ApplyFilters(setCategory: true, category: null, setApp: true, app: null, time: TimeFilter.Any);

    public bool HasActiveFilters => Store.ActiveCategory is not null || Store.ActiveAppId is not null || Store.TimeFilter.IsActive;

    public bool IsFiltering => Store.SearchQuery.Length > 0 || HasActiveFilters;

    private string FilterTitle()
    {
        var parts = new List<string>();
        if (Store.TimeFilter.IsActive) parts.Add(Store.TimeFilter.Label);
        if (Store.ActiveCategory is { } c) parts.Add(c.Label());
        if (Store.ActiveAppId is { } a) parts.Add(AppName(a));
        return parts.Count == 0 ? "Filter" : string.Join(" · ", parts);
    }

    private string FilterGlyph()
    {
        if (Store.ActiveCategory is { } c) return c.Glyph();
        if (Store.ActiveAppId is not null) return ""; // App icon
        if (Store.TimeFilter.IsActive) return "";      // Calendar
        return "";                                     // Filter
    }

    // MARK: Rebuild

    private void StoreDidChange()
    {
        if (_rebuildScheduled) return;
        _rebuildScheduled = true;
        _ui.Post(() =>
        {
            _rebuildScheduled = false;
            var policy = _nextRebuildPolicy ?? SelectionPolicy.Follow;
            _nextRebuildPolicy = null;
            if (policy.Kind != SelectionPolicyKind.First && Model.BuiltRevision == Store.ListRevision) return;
            RebuildNow(policy);
        });
    }

    public void RebuildNow(SelectionPolicy policy)
    {
        var previous = Model.Selection;
        Model.Rebuild(policy);
        _view.ReloadList();
        if (policy.Kind == SelectionPolicyKind.First) _view.ScrollToTop();
        else if (Model.SelectedEntryIndex is { } row && Model.Selection != previous && !_view.IsRowFullyVisible(row)) _view.Reveal(row, false);
        RefreshChrome();
        // Same row, but its content may have changed (edit, OCR, pin): reload the detail either way.
        if (Model.Selection == previous) _displayedDetailKey = null;
        SelectionDidChange();
    }

    public void RefreshChrome()
    {
        var bookmarks = Model.Source == PaletteSource.Bookmarks;
        var filtering = IsFiltering;
        var empty = Model.IsEmpty;
        var emptyTitle = bookmarks
            ? (filtering ? "No bookmarks match" : "No bookmarks yet")
            : (filtering ? "No items match" : "No clips yet");
        var emptyGlyph = filtering ? "" : bookmarks ? "" : "";
        var (sourceTitle, primary, secondary, actions) = FooterParts();
        _view.RefreshChrome(new ChromeState(
            bookmarks,
            bookmarks ? "Search bookmarks" : "Search clipboard history",
            FilterTitle(), FilterGlyph(), HasActiveFilters,
            empty, emptyTitle, emptyGlyph,
            sourceTitle, primary, secondary, actions));
        _footerSignature = $"{sourceTitle}|{primary}|{secondary}|{actions}";
    }

    private (string Source, string? Primary, string? Secondary, bool Actions) FooterParts()
    {
        var pasteFirst = _prefs.PasteAutomatically;
        var entry = Model.SelectedEntry;
        var sourceTitle = Model.Source == PaletteSource.Bookmarks ? "Recents" : "Bookmarks";
        string? primary = null, secondary = null;
        if (entry is not null)
        {
            if (entry.Kind == EntryKind.Folder)
            {
                primary = entry.Collapsed ? "Expand" : "Collapse";
            }
            else
            {
                primary = pasteFirst ? "Paste" : "Copy";
                secondary = pasteFirst ? "Copy" : "Paste";
            }
        }
        var actions = entry?.Kind is EntryKind.History or EntryKind.Bookmark;
        return (sourceTitle, primary, secondary, actions);
    }

    /// <summary>Footer labels, for tests: "Bookmarks|Paste|Copy|True".</summary>
    public string FooterSignature => _footerSignature;

    private void UpdateFooter()
    {
        var (s, p, sec, a) = FooterParts();
        if ($"{s}|{p}|{sec}|{a}" != _footerSignature) RefreshChrome();
    }

    // MARK: Detail

    public void SelectionDidChange()
    {
        UpdateFooter();
        _detailWork?.Dispose();
        _detailWork = null;
        _detailAction = null;
        var generation = ++DetailGeneration;
        if (Model.SelectedEntry is not { Key: { } key } entry)
        {
            _displayedDetailKey = null;
            _view.ShowDetailPlaceholder("", "Select an item");
            return;
        }
        if (_displayedDetailKey == key) return;
        _displayedDetailKey = key;
        switch (entry.Kind)
        {
            case EntryKind.Folder:
                _view.ShowDetailPlaceholder("", entry.Title);
                return;
            case EntryKind.History or EntryKind.Bookmark:
                var clip = entry.Clip!;
                _view.ShowDetailPending(clip.DisplayTitle, PreviewHead(clip.PlainText), clip.Category);
                break;
            default:
                return;
        }
        _detailAction = () => LoadFullDetail(key, generation);
        _detailWork = _ui.Delay(DetailDelay, () =>
        {
            var action = _detailAction;
            _detailAction = null;
            action?.Invoke();
        });
    }

    private static string PreviewHead(string? text) =>
        text is null ? "" : text.Length > 800 ? text[..800] : text;

    /// <summary>Loads the pending detail now instead of after the delay (tests, edits).</summary>
    public void FlushDetail()
    {
        var action = _detailAction;
        _detailAction = null;
        _detailWork?.Dispose();
        _detailWork = null;
        action?.Invoke();
    }

    public bool IsCurrentDetail(int generation) => generation == DetailGeneration;

    private void LoadFullDetail(EntryKey key, int generation)
    {
        if (generation != DetailGeneration || Model.SelectedEntry is not { } entry || entry.Key != key) return;
        DetailContent content;
        if (entry.History is { } item)
        {
            content = new DetailContent
            {
                Text = item.PlainText ?? item.DisplayTitle,
                LoadImage = item.ContentType == ContentType.Image ? () => Store.LoadImageData(item.Id) : null,
                ImageKey = item.Id,
                AppId = item.AppId,
                AppName = AppName(item.AppId),
                Category = item.Category,
                LinkUrl = ContentClassifier.LinkPreviewUrl(item.PlainText),
                CharCount = item.CharCount,
                WordCount = item.WordCount,
                CopyCount = item.CopyCount,
                PasteCount = item.PasteCount,
                Events = Store.ActivityTimeline(item.Id),
            };
        }
        else if (entry.Bookmark is { } bookmark)
        {
            content = new DetailContent
            {
                Text = bookmark.PlainText ?? bookmark.DisplayTitle,
                LoadImage = bookmark.ContentType == ContentType.Image ? () => Store.LoadBookmarkImageData(bookmark.Id) : null,
                ImageKey = bookmark.Id,
                AppId = bookmark.AppId,
                AppName = AppName(bookmark.AppId),
                Category = bookmark.Category,
                LinkUrl = ContentClassifier.LinkPreviewUrl(bookmark.PlainText),
                FolderName = Store.Folder(bookmark.FolderId)?.Name,
                CharCount = bookmark.CharCount,
                WordCount = bookmark.WordCount,
                BookmarkedAt = bookmark.BookmarkedAt,
            };
        }
        else
        {
            return;
        }
        Log.Debug("palette.detail", "detail content loaded",
            ("kind", key.Kind.ToString()), ("id", key.Id), ("category", content.Category.Raw()), ("chars", content.CharCount),
            ("hasImage", content.LoadImage is not null), ("hasLinkPreview", content.LinkUrl is not null), ("activityEvents", content.Events?.Count ?? 0));
        _view.ShowDetail(content, generation);
    }

    // MARK: Actions

    private ClipBase? SelectedClip => Model.SelectedEntry?.Clip;

    public void PerformOnSelection(PaletteAction action)
    {
        if (action == PaletteAction.Delete && Model.SelectedEntry is { Kind: EntryKind.Folder, FolderId: { } folderId })
        {
            DeleteFolder(folderId);
            return;
        }
        if (SelectedClip is { } clip) Perform(action, clip);
    }

    public void ActivatePrimary(bool secondary = false, bool withoutFormatting = false)
    {
        if (_view.SheetOpen || Model.SelectedEntry is not { } entry) return;
        Log.Debug("palette.action", "primary row activation requested", ("entryKind", entry.Kind.ToString()), ("secondary", secondary), ("withoutFormatting", withoutFormatting));
        if (entry.Kind == EntryKind.Folder)
        {
            if (!secondary && entry.FolderId is { } id) ToggleFolder(id);
            return;
        }
        var pasteFirst = _prefs.PasteAutomatically;
        var paste = secondary ? !pasteFirst : pasteFirst;
        if (entry.Clip is { } clip) Deliver(clip, paste, withoutFormatting);
    }

    private void Deliver(ClipBase clip, bool paste, bool withoutFormatting)
    {
        // Hide first so the previous app is back in front when the paste lands.
        if (paste) OnHide?.Invoke();
        switch (clip)
        {
            case HistoryItem item:
                Store.Select(item, paste, withoutFormatting);
                break;
            case BookmarkItem bookmark:
                Store.SelectBookmark(bookmark, paste, withoutFormatting);
                if (!paste) PresentAction(ActionKind.Copied, bookmark.Id);
                break;
        }
    }

    public void Perform(PaletteAction action, ClipBase target)
    {
        if (_view.SheetOpen) return;
        Log.Debug("palette.action", "palette action requested", [.. LogMeta.Clip(target), ("action", action.ToString())]);
        switch (action, target)
        {
            case (PaletteAction.Copy, _):
                Deliver(target, paste: false, withoutFormatting: false);
                break;
            case (PaletteAction.Paste, _):
                Deliver(target, paste: true, withoutFormatting: false);
                break;
            case (PaletteAction.AddToStack, HistoryItem item):
                Store.AddToPasteStack(item);
                break;
            case (PaletteAction.Edit, HistoryItem item):
                PresentEditSheet(item.PlainText ?? "", text => Store.UpdateContent(item, text));
                break;
            case (PaletteAction.Edit, BookmarkItem bookmark):
                PresentEditSheet(bookmark.PlainText ?? "", text => Store.UpdateBookmarkContent(bookmark, text));
                break;
            case (PaletteAction.ToggleBookmark, HistoryItem item):
                Store.ToggleBookmark(item);
                break;
            case (PaletteAction.TogglePin, HistoryItem item):
                Model.Mutate(() => Store.TogglePin(item));
                AfterMutation();
                break;
            case (PaletteAction.Delete, HistoryItem item):
                Model.Mutate(() => Store.Delete(item));
                AfterMutation();
                break;
            case (PaletteAction.Delete, BookmarkItem bookmark):
                Model.Mutate(() => Store.DeleteBookmark(bookmark));
                AfterMutation();
                break;
            // Bookmark rows have no pin / stack / bookmark toggle.
        }
    }

    private void AfterMutation()
    {
        _view.ReloadList();
        if (Model.SelectedEntryIndex is { } row && !_view.IsRowFullyVisible(row)) _view.Reveal(row, movingUp: false);
        RefreshChrome();
        SelectionDidChange();
    }

    public void ToggleFolder(string folderId)
    {
        Log.Debug("palette.folder", "bookmark folder toggled", ("id", folderId));
        Model.ToggleFolder(folderId);
        _view.ReloadList();
        RefreshChrome();
    }

    public void DeleteFolder(string folderId)
    {
        Log.Debug("palette.folder", "bookmark folder deletion requested", ("id", folderId));
        if (Store.Folder(folderId) is not { } folder) return;
        Model.Mutate(() => Store.DeleteFolder(folder));
        AfterMutation();
    }

    public void BookmarkInto(HistoryItem item, string? folderId) => Store.Bookmark(item, Store.Folder(folderId));

    public void MoveBookmark(BookmarkItem item, string? folderId)
    {
        Model.Mutate(() => Store.MoveBookmark(item, Store.Folder(folderId)));
        AfterMutation();
    }

    public void ShowActionsMenu()
    {
        if (Model.SelectedEntry is not { } entry || Model.SelectedEntryIndex is not { } row) return;
        Log.Debug("palette.action", "actions menu opened", ("entryKind", entry.Kind.ToString()), ("row", row));
        if (entry.Kind is not (EntryKind.History or EntryKind.Bookmark or EntryKind.Folder)) return;
        if (!_view.IsRowFullyVisible(row)) _view.Reveal(row, false);
        _view.ShowActionsMenu(entry, row);
    }

    // MARK: Toast

    public void PresentAction(ActionKind kind, string itemId)
    {
        _view.ShowToast(kind);
        _view.SetRecentlyActed(itemId);
        _actedClear?.Dispose();
        _actedClear = _ui.Delay(TimeSpan.FromMilliseconds(1750), () => _view.SetRecentlyActed(null));
    }

    // MARK: Sheets

    public void PresentEditSheet(string text, Action<string> onSave)
    {
        Log.Debug("palette.sheet", "edit sheet opened", ("chars", text.Length));
        _view.PresentEditSheet(text, value =>
        {
            onSave(value);
            _displayedDetailKey = null;
            SelectionDidChange();
            FlushDetail();
        });
    }

    public void PresentFolderSheet(FolderSheetMode mode, string id, string currentName = "")
    {
        Log.Debug("palette.sheet", "folder sheet opened", ("mode", mode.ToString()), ("id", id), ("rename", mode == FolderSheetMode.Rename));
        _view.PresentFolderSheet(mode == FolderSheetMode.Rename, mode == FolderSheetMode.Rename ? currentName : "", value =>
        {
            switch (mode)
            {
                case FolderSheetMode.CreateWithHistory:
                    var folder = Store.CreateFolder(value);
                    if (Store.Items.Find(i => i.Id == id) is { } item) Store.Bookmark(item, folder);
                    break;
                case FolderSheetMode.CreateWithBookmark:
                    var created = Store.CreateFolder(value);
                    if (Store.Bookmarks.Find(b => b.Id == id) is { } bookmark) MoveBookmark(bookmark, created.Id);
                    break;
                case FolderSheetMode.Rename:
                    if (Store.Folder(id) is { } existing) Store.RenameFolder(existing, value);
                    break;
            }
        });
    }
}
