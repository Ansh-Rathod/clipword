namespace Clipword.Tests;

/// <summary>Runs posted work and timers when the test says so (the UI thread stand-in).</summary>
public sealed class ManualDispatcher : IUiDispatcher
{
    private readonly List<Timer> _pending = [];

    public void Post(Action action) => action();

    public IDisposable Delay(TimeSpan delay, Action action)
    {
        var timer = new Timer(action);
        _pending.Add(timer);
        return timer;
    }

    /// <summary>Background work runs inline (deterministic tests).</summary>
    public void Background<T>(Func<CancellationToken, T> work, Action<T> done, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        var result = work(token);
        if (!token.IsCancellationRequested) done(result);
    }

    /// <summary>Fires every pending timer (repeatedly, for timers that schedule more).</summary>
    public void Flush()
    {
        for (var round = 0; round < 10 && _pending.Count > 0; round++)
        {
            var due = _pending.ToList();
            _pending.Clear();
            foreach (var t in due) if (!t.Cancelled) t.Action();
        }
    }

    private sealed class Timer(Action action) : IDisposable
    {
        public Action Action => action;
        public bool Cancelled;
        public void Dispose() => Cancelled = true;
    }
}

/// <summary>The palette window as a plain object: a fixed viewport of rows, a search box and counters.</summary>
public sealed class FakeView : IPaletteView
{
    public const double RowHeight = 30, PadTop = 6;
    public double ViewportHeight = 420; // ~14 rows, like the real list
    public int Reloads, HighlightRefreshes, Toasts, ActionMenus, FilterMenus;
    public ChromeState? Chrome;
    public DetailContent? Detail;
    public string? PendingTitle, PlaceholderTitle;
    public ActionKind? LastToast;
    public string? Acted;
    public Action<string>? SheetConfirm;
    public string? SheetText;
    public bool SheetIsEdit;

    public void ReloadList() => Reloads++;
    public void RefreshHighlight() => HighlightRefreshes++;

    private static double Top(int row) => PadTop + row * RowHeight;

    public bool IsRowFullyVisible(int row) =>
        Top(row) >= ScrollOffset - 0.5 && Top(row) + RowHeight <= ScrollOffset + ViewportHeight + 0.5;

    public Func<int>? EntryCount;
    public Func<int, bool>? IsFirstSelectable;
    public Func<int, bool>? IsSectionAbove;

    public void Reveal(int row, bool movingUp)
    {
        if (IsFirstSelectable?.Invoke(row) == true) { ScrollOffset = 0; return; }
        var top = Top(row);
        var bottom = top + RowHeight;
        if (movingUp && IsSectionAbove?.Invoke(row) == true) top -= RowHeight;
        if (top < ScrollOffset) ScrollOffset = top;
        else if (bottom > ScrollOffset + ViewportHeight) ScrollOffset = bottom - ViewportHeight;
    }

    public void ScrollToTop() => ScrollOffset = 0;
    public void ScrollToEnd() => ScrollOffset = Math.Max(0, Top(EntryCount?.Invoke() ?? 0) + PadTop - ViewportHeight);
    private double _offset;
    public double ScrollOffset { get => _offset; set => _offset = Math.Max(0, value); }
    public void SetRecentlyActed(string? itemId) => Acted = itemId;

    public string SearchText { get; set; } = "";
    public bool SearchHasFocus { get; set; } = true;
    public bool SearchHasSelectedText { get; set; }
    public int SearchFocusRequests;
    public bool LastSelectAll;
    public void FocusSearch(bool selectAll) { SearchFocusRequests++; LastSelectAll = selectAll; SearchHasFocus = true; }

    public void RefreshChrome(ChromeState state) => Chrome = state;
    public void ShowToast(ActionKind kind) { Toasts++; LastToast = kind; }

    public void ShowDetailPlaceholder(string glyph, string title) { PlaceholderTitle = title; Detail = null; }
    public void ShowDetailPending(string title, string previewText, Category category) { PendingTitle = title; Detail = null; }
    public void ShowDetail(DetailContent content, int generation) => Detail = content;

    public void ShowActionsMenu(PaletteEntry entry, int row) => ActionMenus++;
    public void ShowFilterMenu() => FilterMenus++;
    public bool SheetOpen => SheetConfirm is not null;
    public void PresentEditSheet(string text, Action<string> onSave) { SheetText = text; SheetConfirm = onSave; SheetIsEdit = true; }
    public void PresentFolderSheet(bool rename, string name, Action<string> onConfirm) { SheetText = name; SheetConfirm = onConfirm; SheetIsEdit = false; }
    public void DismissSheet() { SheetConfirm = null; SheetText = null; }
}

/// <summary>A store, controller and fake view wired like the app.</summary>
public sealed class Palette : IDisposable
{
    public readonly Env Env;
    public readonly ManualDispatcher Ui = new();
    public readonly FakeView View = new();
    public readonly PaletteController Controller;
    public int Hides, Quits, Settings, OpenShortcuts;

    public Palette(int seed = 0, Action<Env>? setup = null, bool heavySeed = true)
    {
        Env = new Env(seed, heavySeed);
        setup?.Invoke(Env);
        Controller = new PaletteController(Env.Store, Env.Prefs, Ui, () => Env.Now)
        {
            OnHide = () => Hides++,
            OnQuit = () => Quits++,
            OnShowSettings = () => Settings++,
            OnOpenShortcut = () => OpenShortcuts++,
            OpenShortcut = Hotkey.Parse(Env.Prefs.OpenShortcut),
        };
        View.EntryCount = () => Model.Entries.Count;
        View.IsFirstSelectable = row => Model.SelectableRows.Count > 0 && Model.SelectableRows[0] == row;
        View.IsSectionAbove = row => row > 0 && Model.Entries[row - 1].Kind == EntryKind.Section;
        Controller.Attach(View);
        Controller.PaletteWillShow();
    }

    public PaletteModel Model => Controller.Model;
    public HistoryStore Store => Env.Store;

    public bool Key(Key key, Mods mods = Mods.None)
    {
        var handled = Controller.HandleKeyDown(key, VirtualKeyFor(key), mods);
        return handled;
    }

    public void Press(Key key, int times = 1, Mods mods = Mods.None)
    {
        for (var i = 0; i < times; i++) Key(key, mods);
    }

    public void Type(string query)
    {
        View.SearchText = query;
        Controller.SearchTextChanged(query);
        Ui.Flush();
    }

    public ClipBase? Selected => Model.SelectedEntry?.Clip;

    private static int VirtualKeyFor(Key key) => key switch
    {
        Clipword.Core.Key.Down => 0x28, Clipword.Core.Key.Up => 0x26, Clipword.Core.Key.PageDown => 0x22, Clipword.Core.Key.PageUp => 0x21,
        Clipword.Core.Key.Home => 0x24, Clipword.Core.Key.End => 0x23, Clipword.Core.Key.Enter => 0x0D, Clipword.Core.Key.Escape => 0x1B,
        Clipword.Core.Key.Back => 0x08, Clipword.Core.Key.Delete => 0x2E, Clipword.Core.Key.Tab => 0x09,
        Clipword.Core.Key.Slash => 0xBF, Clipword.Core.Key.Comma => 0xBC,
        _ => key.ToString()[0],
    };

    public void Dispose() => Env.Dispose();
}
