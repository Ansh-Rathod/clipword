namespace Clipword.Core;

[Flags]
public enum Mods { None = 0, Ctrl = 1, Alt = 2, Shift = 4, Win = 8 }

public enum Key
{
    Other, Down, Up, PageDown, PageUp, Home, End, Enter, Escape, Back, Delete, Tab,
    // Letter / punctuation keys used by shortcuts (layout-independent virtual keys)
    A, B, C, E, K, P, Q, V, W, X, Z, Slash, Comma,
}

/// <summary>Everything the detail pane shows for one clip or bookmark.</summary>
public sealed class DetailContent
{
    public required string Text { get; init; }
    /// <summary>Loads the image blob on demand: multi-MB SQLite reads must not happen on the UI thread.</summary>
    public Func<byte[]?>? LoadImage { get; init; }
    public string? ImageKey { get; init; }
    public string? AppId { get; init; }
    public required string AppName { get; init; }
    public Category Category { get; init; }
    public Uri? LinkUrl { get; init; }
    public string? FolderName { get; init; }
    public int CharCount { get; init; }
    public int WordCount { get; init; }
    public int? CopyCount { get; init; }
    public int? PasteCount { get; init; }
    public IReadOnlyList<ActivityEvent> Events { get; init; } = [];
    public DateTime? BookmarkedAt { get; init; }
}

public enum FolderSheetMode { CreateWithHistory, CreateWithBookmark, Rename }

/// <summary>The palette window as the controller sees it (implemented by the WinUI window, and by a fake in tests).</summary>
public interface IPaletteView
{
    // List
    void ReloadList();
    void RefreshHighlight();
    bool IsRowFullyVisible(int row);
    void Reveal(int row, bool movingUp);
    void ScrollToTop();
    void ScrollToEnd();
    double ScrollOffset { get; set; }
    void SetRecentlyActed(string? itemId);

    // Search box
    string SearchText { get; set; }
    bool SearchHasFocus { get; }
    bool SearchHasSelectedText { get; }
    void FocusSearch(bool selectAll);

    // Chrome
    void RefreshChrome(ChromeState state);
    void ShowToast(ActionKind kind);

    // Detail
    void ShowDetailPlaceholder(string glyph, string title);
    void ShowDetailPending(string title, string previewText, Category category);
    void ShowDetail(DetailContent content, int generation);

    // Menus & sheets
    void ShowActionsMenu(PaletteEntry entry, int row);
    void ShowFilterMenu();
    bool SheetOpen { get; }
    void PresentEditSheet(string text, Action<string> onSave);
    void PresentFolderSheet(bool rename, string name, Action<string> onConfirm);
    void DismissSheet();
}

/// <summary>Search-row, empty-state and footer state for the view to draw.</summary>
public sealed record ChromeState(
    bool Bookmarks,
    string Placeholder,
    string FilterTitle,
    string FilterGlyph,
    bool FilterEmphasized,
    bool Empty,
    string EmptyTitle,
    string EmptyGlyph,
    string SourceTitle,
    string? Primary,
    string? Secondary,
    bool ShowActions);

/// <summary>UI-thread scheduling (the WinUI DispatcherQueue; a manual queue in tests).</summary>
public interface IUiDispatcher
{
    void Post(Action action);
    /// <summary>Runs after a delay; dispose to cancel.</summary>
    IDisposable Delay(TimeSpan delay, Action action);
    /// <summary>Runs <paramref name="work"/> off the UI thread, then <paramref name="done"/> on it (skipped when cancelled).</summary>
    void Background<T>(Func<CancellationToken, T> work, Action<T> done, CancellationToken token);
}
