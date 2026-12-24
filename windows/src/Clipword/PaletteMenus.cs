using Clipword.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Clipword;

/// <summary>Port of <c>PaletteMenus</c>: Fluent menu flyouts rebuilt on every open. Actions route through the controller.</summary>
public static class PaletteMenus
{
    private static FontFamily IconFont => (FontFamily)Application.Current.Resources["IconFont"];

    private static MenuFlyout NewMenu() => new() { ShouldConstrainToRootBounds = false, AreOpenCloseAnimationsEnabled = true };

    private static MenuFlyoutItem Item(string text, string? glyph, Action handler, string? shortcut = null, bool enabled = true)
    {
        var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
        if (glyph is not null) item.Icon = new FontIcon { Glyph = glyph, FontFamily = IconFont };
        if (shortcut is not null) item.KeyboardAcceleratorTextOverride = shortcut;
        item.Click += (_, _) => handler();
        return item;
    }

    private static ToggleMenuFlyoutItem Check(string text, bool isChecked, Action handler, string? badge = null, bool enabled = true, IconElement? icon = null)
    {
        var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = isChecked, IsEnabled = enabled };
        if (badge is not null) item.KeyboardAcceleratorTextOverride = badge;
        if (icon is not null) item.Icon = icon;
        item.Click += (_, _) => handler();
        return item;
    }

    private static MenuFlyoutSubItem Sub(string text, string glyph) =>
        new() { Text = text, Icon = new FontIcon { Glyph = glyph, FontFamily = IconFont } };

    public static MenuFlyout? ForEntry(PaletteEntry entry, PaletteController c, PaletteWindow window) => entry.Kind switch
    {
        EntryKind.History when entry.History is { } item => History(item, c),
        EntryKind.Bookmark when entry.Bookmark is { } bookmark => Bookmark(bookmark, c),
        EntryKind.Folder when entry.FolderId is { } id && c.Store.Folder(id) is { } folder => Folder(folder, c),
        _ => null,
    };

    public static MenuFlyout History(HistoryItem item, PaletteController c)
    {
        var menu = NewMenu();
        menu.Items.Add(Item("Copy", "", () => c.Perform(PaletteAction.Copy, item), "Ctrl+C"));
        menu.Items.Add(Item("Paste", "", () => c.Perform(PaletteAction.Paste, item)));
        menu.Items.Add(Item("Add to Paste Stack", "", () => c.Perform(PaletteAction.AddToStack, item), "Ctrl+Shift+V"));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Edit…", "", () => c.Perform(PaletteAction.Edit, item), "Ctrl+E"));
        menu.Items.Add(Item(item.IsBookmarked ? "Remove Bookmark" : "Bookmark", item.IsBookmarked ? "" : "",
            () => c.Perform(PaletteAction.ToggleBookmark, item), "Alt+B"));
        var currentFolder = c.Store.FolderForHistoryItem(item)?.Id;
        var folders = Sub("Add to Folder", "");
        foreach (var folder in c.Store.Folders)
        {
            var id = folder.Id;
            folders.Items.Add(Check(folder.Name, id == currentFolder, () => c.BookmarkInto(item, id)));
        }
        if (c.Store.Folders.Count > 0) folders.Items.Add(new MenuFlyoutSeparator());
        folders.Items.Add(Item("New Folder…", "", () => c.PresentFolderSheet(FolderSheetMode.CreateWithHistory, item.Id)));
        menu.Items.Add(folders);
        menu.Items.Add(Item(item.IsPinned ? "Unpin" : "Pin", item.IsPinned ? "" : "", () => c.Perform(PaletteAction.TogglePin, item), "Alt+P"));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Delete", "", () => c.Perform(PaletteAction.Delete, item), "Ctrl+Backspace"));
        return menu;
    }

    public static MenuFlyout Bookmark(BookmarkItem item, PaletteController c)
    {
        var menu = NewMenu();
        menu.Items.Add(Item("Copy", "", () => c.Perform(PaletteAction.Copy, item), "Ctrl+C"));
        menu.Items.Add(Item("Paste", "", () => c.Perform(PaletteAction.Paste, item)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Edit…", "", () => c.Perform(PaletteAction.Edit, item), "Ctrl+E"));
        var move = Sub("Move to Folder", "");
        move.Items.Add(Check("Unfiled", item.FolderId is null || c.Store.Folder(item.FolderId) is null, () => c.MoveBookmark(item, null)));
        if (c.Store.Folders.Count > 0) move.Items.Add(new MenuFlyoutSeparator());
        foreach (var folder in c.Store.Folders)
        {
            var id = folder.Id;
            move.Items.Add(Check(folder.Name, string.Equals(item.FolderId, id, StringComparison.OrdinalIgnoreCase), () => c.MoveBookmark(item, id)));
        }
        move.Items.Add(new MenuFlyoutSeparator());
        move.Items.Add(Item("New Folder…", "", () => c.PresentFolderSheet(FolderSheetMode.CreateWithBookmark, item.Id)));
        menu.Items.Add(move);
        menu.Items.Add(Item("Remove Bookmark", "", () => c.Perform(PaletteAction.Delete, item), "Ctrl+Backspace"));
        return menu;
    }

    public static MenuFlyout Folder(BookmarkFolder folder, PaletteController c)
    {
        var menu = NewMenu();
        var collapsed = c.Model.IsCollapsed(folder.Id);
        menu.Items.Add(Item(collapsed ? "Expand" : "Collapse", collapsed ? "" : "", () => c.ToggleFolder(folder.Id)));
        menu.Items.Add(Item("Rename…", "", () => c.PresentFolderSheet(FolderSheetMode.Rename, folder.Id, folder.Name)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("Delete Folder", "", () => c.DeleteFolder(folder.Id), "Ctrl+Backspace"));
        return menu;
    }

    // MARK: Filter

    public static MenuFlyout Filter(PaletteController c, PaletteWindow window)
    {
        var store = c.Store;
        var menu = NewMenu();
        if (c.HasActiveFilters)
        {
            menu.Items.Add(Item("Clear Filters", "", c.ClearFilters));
            menu.Items.Add(new MenuFlyoutSeparator());
        }

        var when = Sub("When", "");
        BuildWhen(when, c, window);
        menu.Items.Add(when);

        var type = Sub("Type", "");
        type.Items.Add(Check("All Types", store.ActiveCategory is null, () => c.ApplyFilters(setCategory: true, category: null)));
        type.Items.Add(new MenuFlyoutSeparator());
        var counts = new Dictionary<Category, int>();
        foreach (var item in store.Items) counts[item.Category] = counts.GetValueOrDefault(item.Category) + 1;
        foreach (var category in Enum.GetValues<Category>())
        {
            var cat = category;
            type.Items.Add(Check(category.Label(), store.ActiveCategory == category, () => c.ApplyFilters(setCategory: true, category: cat),
                counts.GetValueOrDefault(category).ToString("N0"), icon: new FontIcon { Glyph = category.Glyph(), FontFamily = IconFont }));
        }
        menu.Items.Add(type);

        var app = Sub("App", "");
        app.Items.Add(Check("All Apps", store.ActiveAppId is null, () => c.ApplyFilters(setApp: true, app: null)));
        var apps = store.AvailableApps(AppNames.Name);
        if (apps.Count > 0) app.Items.Add(new MenuFlyoutSeparator());
        foreach (var option in apps)
        {
            var id = option.AppId;
            IconElement? icon = AppIcons.Get(id) is { } source ? new ImageIcon { Source = source } : null;
            app.Items.Add(Check(option.Name, store.ActiveAppId == id, () => c.ApplyFilters(setApp: true, app: id), option.Count.ToString("N0"), icon: icon));
        }
        menu.Items.Add(app);
        return menu;
    }

    /// <summary>Presets with clip counts, the latest days that have clips, and a calendar for any range.</summary>
    private static void BuildWhen(MenuFlyoutSubItem sub, PaletteController c, PaletteWindow window)
    {
        var store = c.Store;
        var current = store.TimeFilter;
        var now = DateTime.Now;
        // Count per day once; each preset is then evaluated per day, not per clip.
        var perDay = new Dictionary<DateTime, int>();
        foreach (var item in store.Items)
        {
            if (store.ActiveCategory is { } cat && item.Category != cat) continue;
            if (store.ActiveAppId is { } appId && (item.AppId ?? "unknown") != appId) continue;
            var day = item.LastCopiedAt.Date;
            perDay[day] = perDay.GetValueOrDefault(day) + 1;
        }
        int Count(TimeFilter f) => perDay.Where(kv => f.Contains(kv.Key, now)).Sum(kv => kv.Value);

        sub.Items.Add(Check("Any Time", !current.IsActive, () => c.ApplyFilters(time: TimeFilter.Any)));
        sub.Items.Add(new MenuFlyoutSeparator());
        foreach (var preset in TimeFilter.Presets)
        {
            var total = Count(preset);
            var p = preset;
            sub.Items.Add(Check(preset.Label, current == preset, () => c.ApplyFilters(time: p), total.ToString("N0"), enabled: total > 0 || current == preset));
        }

        var earlier = perDay.Keys.Where(d => d != now.Date && d != now.Date.AddDays(-1)).OrderByDescending(d => d).Take(7).ToList();
        if (earlier.Count > 0)
        {
            sub.Items.Add(new MenuFlyoutSeparator());
            sub.Items.Add(new MenuFlyoutItem { Text = "Recent Days", IsEnabled = false, FontSize = 12 });
            foreach (var day in earlier)
            {
                var filter = TimeFilter.Spanning(day, day);
                sub.Items.Add(Check(TimeFilter.SectionTitle(day, now), current == filter, () => c.ApplyFilters(time: filter), perDay[day].ToString("N0")));
            }
        }

        sub.Items.Add(new MenuFlyoutSeparator());
        var isCustom = current.Kind == TimeFilterKind.Days && !earlier.Any(d => TimeFilter.Spanning(d, d) == current);
        var custom = Check(isCustom ? $"Custom: {current.Label}" : "Custom Range…", isCustom, () => ShowRangePicker(c, window));
        custom.Icon = new FontIcon { Glyph = "", FontFamily = IconFont };
        sub.Items.Add(custom);
    }

    /// <summary>Calendar flyout: click a first and a last day (or one day twice), then Show.</summary>
    public static void ShowRangePicker(PaletteController c, PaletteWindow window)
    {
        var (start, end) = c.Store.SelectableDateRange;
        var calendar = new CalendarView
        {
            SelectionMode = CalendarViewSelectionMode.Multiple,
            MinDate = new DateTimeOffset(start.Date),
            MaxDate = new DateTimeOffset(end.Date),
            IsTodayHighlighted = true,
        };
        var summary = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] };
        var show = new Button { Content = "Show", Style = (Style)Application.Current.Resources["AccentButtonStyle"], IsEnabled = false };
        var footer = new Grid { ColumnSpacing = 12 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(summary);
        Grid.SetColumn(show, 1);
        footer.Children.Add(show);
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(calendar);
        panel.Children.Add(footer);
        var flyout = new Flyout { Content = panel, ShouldConstrainToRootBounds = false, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };

        DateTime? anchor = null;
        DateTime? last = null;
        var updating = false;
        if (c.Store.TimeFilter.Kind == TimeFilterKind.Days)
        {
            anchor = c.Store.TimeFilter.From;
            last = c.Store.TimeFilter.To;
        }

        void Paint()
        {
            updating = true;
            calendar.SelectedDates.Clear();
            if (anchor is { } a)
            {
                var b = last ?? a;
                var from = a < b ? a : b;
                var to = a < b ? b : a;
                for (var d = from; d <= to && (d - from).TotalDays < 400; d = d.AddDays(1)) calendar.SelectedDates.Add(new DateTimeOffset(d));
                summary.Text = TimeFilter.Spanning(from, to).Label;
                show.IsEnabled = true;
            }
            else
            {
                summary.Text = "Pick a day, or a first and last day";
                show.IsEnabled = false;
            }
            updating = false;
        }

        calendar.SelectedDatesChanged += (_, args) =>
        {
            if (updating) return;
            var clicked = args.AddedDates.Count > 0 ? args.AddedDates[0].Date : args.RemovedDates.Count > 0 ? args.RemovedDates[0].Date : (DateTime?)null;
            if (clicked is null) return;
            if (anchor is null || last is not null) { anchor = clicked; last = null; }
            else last = clicked;
            Paint();
        };
        show.Click += (_, _) =>
        {
            if (anchor is not { } a) return;
            flyout.Hide();
            c.ApplyFilters(time: TimeFilter.Spanning(a, last ?? a));
        };
        calendar.Loaded += (_, _) =>
        {
            Paint();
            calendar.SetDisplayDate(new DateTimeOffset(anchor ?? end));
        };
        flyout.ShowAt(window.FilterAnchor);
    }
}
