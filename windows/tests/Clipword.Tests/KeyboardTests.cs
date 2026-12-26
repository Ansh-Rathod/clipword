using System.Diagnostics;
using K = Clipword.Core.Key;

namespace Clipword.Tests;

/// <summary>Every palette shortcut, driven through the controller exactly as the window does.</summary>
public class KeyboardTests
{
    private static Palette Make(int count = 40) => new(setup: env =>
    {
        for (var i = 0; i < count; i++) env.AddText($"clip {i:D3}");
    });

    [Fact]
    public void ArrowsMoveAndClampAtTheEnds()
    {
        using var p = Make();
        Assert.Equal("clip 039", p.Selected!.PlainText); // newest first
        p.Press(K.Up);
        Assert.Equal(0, p.Model.SelectedPosition);
        p.Press(K.Down, 3);
        Assert.Equal(3, p.Model.SelectedPosition);
        p.Press(K.Down, 100);
        Assert.Equal(39, p.Model.SelectedPosition);
        Assert.True(p.View.IsRowFullyVisible(p.Model.SelectedEntryIndex!.Value));
    }

    [Fact]
    public void PageKeysMoveEightAndHomeEndJump()
    {
        using var p = Make();
        p.Press(K.PageDown);
        Assert.Equal(8, p.Model.SelectedPosition);
        p.Press(K.PageUp);
        Assert.Equal(0, p.Model.SelectedPosition);
        p.Press(K.End);
        Assert.Equal(39, p.Model.SelectedPosition);
        Assert.True(p.View.IsRowFullyVisible(p.Model.SelectedEntryIndex!.Value));
        p.Press(K.Home);
        Assert.Equal(0, p.Model.SelectedPosition);
        Assert.Equal(0, p.View.ScrollOffset);
    }

    [Fact]
    public void SelectionStaysOnScreenWhileHoldingArrows()
    {
        using var p = Make(300);
        for (var i = 0; i < 299; i++)
        {
            p.Press(K.Down);
            Assert.True(p.View.IsRowFullyVisible(p.Model.SelectedEntryIndex!.Value), $"down {i}");
        }
        for (var i = 0; i < 299; i++)
        {
            p.Press(K.Up);
            Assert.True(p.View.IsRowFullyVisible(p.Model.SelectedEntryIndex!.Value), $"up {i}");
        }
        Assert.Equal(0, p.View.ScrollOffset); // back at the top, the section header shows
    }

    [Fact]
    public void ScrolledAwaySelectionComesBackOnFirstPress()
    {
        using var p = Make(100);
        p.View.ScrollOffset = 2000;
        p.Press(K.Down);
        Assert.Equal(0, p.Model.SelectedPosition); // didn't move, only revealed
        Assert.True(p.View.IsRowFullyVisible(p.Model.SelectedEntryIndex!.Value));
    }

    [Fact]
    public void EnterPastesAndCtrlEnterCopies()
    {
        using var p = Make();
        p.Press(K.Enter);
        Assert.Equal(1, p.Hides);
        Assert.Equal(1, p.Env.Paster.Pastes);
        Assert.Equal("clip 039", p.Env.Clipboard.Current!.PlainText);

        p.Press(K.Down);
        p.Key(K.Enter, Mods.Ctrl);
        Assert.Equal(1, p.Env.Paster.Pastes); // copy only
        Assert.Equal(1, p.Hides);
    }

    [Fact]
    public void ReturnKeySettingSwapsPasteAndCopy()
    {
        using var p = Make();
        p.Env.Prefs.PasteAutomatically = false;
        p.Press(K.Enter);
        Assert.Equal(0, p.Env.Paster.Pastes);
        Assert.Equal(1, p.Env.Clipboard.Writes);
        p.Key(K.Enter, Mods.Ctrl);
        Assert.Equal(1, p.Env.Paster.Pastes);
    }

    [Fact]
    public void ShiftEnterPastesWithoutFormatting()
    {
        using var p = Make();
        p.Key(K.Enter, Mods.Shift);
        Assert.True(p.Env.Clipboard.WithoutFormatting);
        Assert.Equal(1, p.Env.Paster.Pastes);
    }

    [Fact]
    public void CtrlCCopiesUnlessTheQueryTextIsSelected()
    {
        using var p = Make();
        Assert.True(p.Key(K.C, Mods.Ctrl));
        Assert.Equal(1, p.Env.Clipboard.Writes);
        p.View.SearchHasSelectedText = true;
        Assert.False(p.Key(K.C, Mods.Ctrl)); // the search box copies its text
        Assert.Equal(1, p.Env.Clipboard.Writes);
    }

    [Fact]
    public void CtrlBackspaceDeletesAndKeepsTheSlot()
    {
        using var p = Make();
        p.Press(K.Down, 5);
        var next = p.Model.Entries[p.Model.SelectedEntryIndex!.Value + 1].Clip!.Id;
        p.Key(K.Back, Mods.Ctrl);
        Assert.Equal(39, p.Store.Items.Count);
        Assert.Equal(5, p.Model.SelectedPosition);
        Assert.Equal(next, p.Selected!.Id);
    }

    [Fact]
    public void AltPPinsAndTheSelectionFollows()
    {
        using var p = Make();
        p.Press(K.Down, 10);
        var id = p.Selected!.Id;
        p.Key(K.P, Mods.Alt);
        Assert.True(((HistoryItem)p.Selected!).IsPinned);
        Assert.Equal(id, p.Selected!.Id);
        Assert.Equal("Pinned", p.Model.Entries[0].Title);
        Assert.Equal(ActionKind.Pinned, p.View.LastToast);
        p.Key(K.P, Mods.Alt);
        Assert.False(((HistoryItem)p.Selected!).IsPinned);
        Assert.Equal(id, p.Selected!.Id);
    }

    [Fact]
    public void AltBBookmarksAndCtrlBSwitchesSourceRememberingSelection()
    {
        using var p = Make();
        p.Press(K.Down, 2);
        var historySelection = p.Selected!.Id;
        p.Key(K.B, Mods.Alt);
        Assert.Single(p.Store.Bookmarks);
        p.Key(K.B, Mods.Ctrl);
        Assert.Equal(PaletteSource.Bookmarks, p.Model.Source);
        Assert.IsType<BookmarkItem>(p.Selected);
        p.Key(K.B, Mods.Ctrl);
        Assert.Equal(PaletteSource.History, p.Model.Source);
        Assert.Equal(historySelection, p.Selected!.Id);
    }

    [Fact]
    public void CtrlShiftVAddsToThePasteStack()
    {
        using var p = Make();
        p.Key(K.V, Mods.Ctrl | Mods.Shift);
        p.Press(K.Down);
        p.Key(K.V, Mods.Ctrl | Mods.Shift);
        Assert.Equal(2, p.Store.PasteStack.Count);
        Assert.Equal("clip 039", p.Store.PopPasteStack()!.PlainText);
    }

    [Fact]
    public void CtrlEEditsAndSavingUpdatesTheClip()
    {
        using var p = Make();
        p.Key(K.E, Mods.Ctrl);
        Assert.True(p.View.SheetOpen);
        Assert.Equal("clip 039", p.View.SheetText);
        // Keys other than the window shortcuts belong to the sheet.
        Assert.False(p.Key(K.Down));
        p.View.SheetConfirm!("edited text");
        p.View.DismissSheet();
        Assert.Contains(p.Store.Items, i => i.PlainText == "edited text");
    }

    [Fact]
    public void EscapeClearsSearchThenDateFilterThenHides()
    {
        using var p = Make();
        p.Type("clip 01");
        p.Controller.ApplyFilters(time: TimeFilter.Presets[0]);
        p.Press(K.Escape);
        Assert.Equal("", p.View.SearchText);
        Assert.True(p.Store.TimeFilter.IsActive);
        p.Press(K.Escape);
        Assert.False(p.Store.TimeFilter.IsActive);
        Assert.Equal(0, p.Hides);
        p.Press(K.Escape);
        Assert.Equal(1, p.Hides);
    }

    [Fact]
    public void WindowShortcuts()
    {
        using var p = Make();
        Assert.True(p.Key(K.K, Mods.Ctrl));
        Assert.Equal(1, p.View.ActionMenus);
        Assert.True(p.Key(K.Comma, Mods.Ctrl));
        Assert.Equal(1, p.Settings);
        Assert.True(p.Key(K.W, Mods.Ctrl));
        Assert.Equal(1, p.Hides);
        Assert.True(p.Key(K.Q, Mods.Ctrl));
        Assert.Equal(1, p.Quits);
        p.View.SearchHasFocus = false;
        Assert.True(p.Key(K.Slash, Mods.Ctrl));
        Assert.True(p.View.SearchHasFocus);
        Assert.True(p.Controller.HandleKeyDown(K.V, 'V', Mods.Ctrl | Mods.Alt | Mods.Shift)); // the open shortcut closes
        Assert.Equal(1, p.OpenShortcuts);
    }

    [Fact]
    public void TypingGoesToTheSearchBox()
    {
        using var p = Make();
        p.View.SearchHasFocus = false;
        Assert.False(p.Key(K.Other));
        Assert.True(p.View.SearchHasFocus);
        Assert.False(p.Key(K.V, Mods.Ctrl)); // paste into the query
    }

    [Fact]
    public void SearchSelectsTheBestMatchFirst()
    {
        using var p = Make();
        p.Press(K.Down, 5);
        p.Type("clip 007");
        Assert.Equal("clip 007", p.Selected!.PlainText);
        Assert.Equal(0, p.Model.SelectedPosition);
        p.Type("");
        Assert.Equal(40, p.Store.DisplayedItems.Count);
    }

    [Fact]
    public void DetailLoadsAfterTheSelectionSettles()
    {
        using var p = Make();
        p.Press(K.Down);
        Assert.Null(p.View.Detail); // pending while keys repeat
        p.Ui.Flush();
        Assert.Equal("clip 038", p.View.Detail!.Text);
        Assert.Equal(1, p.View.Detail.CopyCount);
    }
}

public class ListModelTests
{
    [Fact]
    public void SectionsByDayWithPinsOnTop()
    {
        using var p = new Palette(setup: env =>
        {
            env.Now = env.Now.AddDays(-3);
            env.AddText("old");
            env.Now = env.Now.AddDays(2);
            env.AddText("yesterday");
            env.Now = env.Now.AddDays(1);
            var pin = env.AddText("today");
            env.Store.TogglePin(pin);
            env.AddText("today 2");
        });
        var titles = p.Model.Entries.Select(e => e.Kind == EntryKind.Section ? "#" + e.Title : e.Clip!.PlainText).ToList();
        Assert.Equal("#Pinned", titles[0]);
        Assert.Equal("today", titles[1]);
        Assert.Equal("#Today", titles[2]);
        Assert.Equal("today 2", titles[3]);
        Assert.Equal("#Yesterday", titles[4]);
        Assert.Equal("yesterday", titles[5]);
        Assert.Equal("old", titles[^1]);
    }

    [Fact]
    public void PaletteKeepsThePinnedSectionOnTopLikeTheMacApp()
    {
        using var p = new Palette(setup: env =>
        {
            env.Prefs.PinPosition = PinPosition.Bottom;
            env.Store.TogglePin(env.AddText("pin"));
            env.AddText("a");
        });
        // The Mac palette always lists pins first; Pin position only orders the store.
        Assert.Equal("Pinned", p.Model.Entries[0].Title);
        Assert.Equal("pin", p.Model.Entries[1].Clip!.PlainText);
    }

    [Fact]
    public void FoldersCollapseAndEmptyFoldersShowAPlaceholder()
    {
        using var p = new Palette(setup: env =>
        {
            var a = env.AddText("a");
            var folder = env.Store.CreateFolder("Work");
            env.Store.CreateFolder("Empty");
            env.Store.Bookmark(a, folder);
        });
        p.Key(Core.Key.B, Mods.Ctrl);
        Assert.Contains(p.Model.Entries, e => e.Kind == EntryKind.EmptyFolder);
        var work = p.Model.Entries.First(e => e.Kind == EntryKind.Folder && e.Title == "Work");
        var before = p.Model.Entries.Count;
        p.Controller.ToggleFolder(work.FolderId!);
        Assert.Equal(before - 1, p.Model.Entries.Count);
        p.Controller.ToggleFolder(work.FolderId!);
        Assert.Equal(before, p.Model.Entries.Count);
    }
}

public class PerformanceTests
{
    [Fact]
    public void TwentyThousandClipsStayFast()
    {
        using var p = new Palette(seed: 20_000, heavySeed: false);
        Assert.Equal(20_000, p.Store.Items.Count);

        var sw = Stopwatch.StartNew();
        p.Controller.RebuildNow(SelectionPolicy.Follow);
        Assert.True(sw.ElapsedMilliseconds < 250, $"rebuild {sw.ElapsedMilliseconds} ms");

        sw.Restart();
        for (var i = 0; i < 2000; i++) p.Press(Core.Key.Down);
        var perKey = sw.Elapsed.TotalMilliseconds / 2000;
        Assert.True(perKey < 1, $"arrow {perKey:F3} ms");

        sw.Restart();
        p.Press(Core.Key.End);
        p.Press(Core.Key.Home);
        Assert.True(sw.ElapsedMilliseconds < 20, $"end/home {sw.ElapsedMilliseconds} ms");

        sw.Restart();
        p.Type("lorem ipsum");
        Assert.True(sw.ElapsedMilliseconds < 1500, $"search {sw.ElapsedMilliseconds} ms");
        Assert.NotEmpty(p.Store.DisplayedItems);
    }
}
