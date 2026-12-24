using Clipword.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Clipword;

public enum RowHighlight { None, Idle, Emphasized }

/// <summary>
/// One 30 px palette row, built in code and reconfigured in place as the list
/// recycles containers (no bindings, no per-row allocations while scrolling).
/// Layout matches the Mac cell: 12 px list inset, 8 px corner radius.
/// </summary>
public sealed partial class PaletteRow : Grid
{
    private const double Inset = 12;

    private static Style S(string key) => (Style)Application.Current.Resources[key];
    private static readonly FontFamily Icons = (FontFamily)Application.Current.Resources["IconFont"];

    private readonly Border _fill = new() { CornerRadius = new CornerRadius(8), Margin = new Thickness(Inset, 1, Inset, 1) };
    private readonly Border _acted = new() { Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
    private readonly FontIcon _icon = new() { FontSize = 14, Width = 16, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center, MaxLines = 1 };
    private readonly TextBlock _trailing = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    private readonly FontIcon _pin = new() { FontSize = 11, Glyph = "", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly FontIcon _bookmark = new() { FontSize = 11, Glyph = "", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _right = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _content = new();

    private EntryKind _kind;
    private RowHighlight _highlight;
    private bool _hover;
    private bool _actedOn;

    /// <summary>Entry index of the row (set by the list on every reuse).</summary>
    public int Index { get; set; } = -1;

    public static event Action<PaletteRow, bool>? Clicked;
    public static event Action<PaletteRow, FrameworkElement, Windows.Foundation.Point>? RowContextRequested;

    public PaletteRow()
    {
        Height = 30;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _icon.FontFamily = Icons;
        _pin.FontFamily = Icons;
        _bookmark.FontFamily = Icons;
        _right.Children.Add(_trailing);
        _right.Children.Add(_pin);
        _right.Children.Add(_bookmark);

        _content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _content.Children.Add(_title);
        Grid.SetColumn(_right, 1);
        _content.Children.Add(_right);

        Children.Add(_fill);
        Children.Add(_acted);
        Children.Add(_icon);
        Children.Add(_content);

        PointerEntered += (_, _) => { _hover = true; ApplyFill(); };
        PointerExited += (_, _) => { _hover = false; ApplyFill(); };
        PointerCanceled += (_, _) => { _hover = false; ApplyFill(); };
        Tapped += (_, e) => { e.Handled = true; Clicked?.Invoke(this, false); };
        DoubleTapped += (_, e) => { e.Handled = true; Clicked?.Invoke(this, true); };
        RightTapped += OnRightTapped;
    }

    private void OnRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        RowContextRequested?.Invoke(this, this, e.GetPosition(this));
    }

    public void Configure(PaletteEntry entry, RowHighlight highlight, bool acted)
    {
        _kind = entry.Kind;
        _actedOn = acted;
        var indent = entry.Indented ? 18 : 0;
        switch (entry.Kind)
        {
            case EntryKind.Section:
                _icon.Visibility = Visibility.Collapsed;
                _right.Visibility = Visibility.Collapsed;
                _acted.Visibility = Visibility.Collapsed;
                _title.Text = entry.Title;
                _title.FontSize = 11;
                _title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                _title.VerticalAlignment = VerticalAlignment.Bottom;
                _content.Margin = new Thickness(Inset + 8, 0, Inset, 5);
                _title.Style = S("RowTextSecondary");
                _highlight = RowHighlight.None;
                ApplyFill();
                return;
            case EntryKind.EmptyFolder:
                _icon.Visibility = Visibility.Collapsed;
                _right.Visibility = Visibility.Collapsed;
                _acted.Visibility = Visibility.Collapsed;
                _title.Text = "Empty folder";
                _title.FontSize = 12.5;
                _title.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
                _title.FontStyle = Windows.UI.Text.FontStyle.Normal;
                _title.VerticalAlignment = VerticalAlignment.Center;
                _content.Margin = new Thickness(Inset + 10 + indent + 22, 0, Inset, 0);
                _title.Style = S("RowTextTertiary");
                _highlight = RowHighlight.None;
                ApplyFill();
                return;
        }

        _title.FontSize = 13;
        _title.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
        _title.VerticalAlignment = VerticalAlignment.Center;
        _icon.Visibility = Visibility.Visible;
        _right.Visibility = Visibility.Visible;
        var x = Inset + 10 + indent;
        _icon.Margin = new Thickness(x, 0, 0, 0);
        _acted.Margin = new Thickness(x - 7, 0, 0, 0);
        _content.Margin = new Thickness(x + 24, 0, Inset + 10, 0);

        if (entry.Kind == EntryKind.Folder)
        {
            _icon.Glyph = entry.Collapsed ? "" : "";
            _icon.FontSize = 10;
            _title.Text = entry.Title;
            _trailing.Text = entry.Count == 1 ? "1 item" : $"{entry.Count} items";
            _trailing.Visibility = Visibility.Visible;
            _pin.Visibility = Visibility.Collapsed;
            _bookmark.Visibility = Visibility.Collapsed;
            _acted.Visibility = Visibility.Collapsed;
        }
        else
        {
            var clip = entry.Clip!;
            _icon.Glyph = ModelLabels.RowGlyph(clip.ContentType, clip.Category);
            _icon.FontSize = 14;
            _title.Text = clip.DisplayTitle;
            _trailing.Visibility = Visibility.Collapsed;
            var history = entry.History;
            _pin.Visibility = history?.IsPinned == true ? Visibility.Visible : Visibility.Collapsed;
            _bookmark.Visibility = history?.IsBookmarked == true ? Visibility.Visible : Visibility.Collapsed;
            _acted.Visibility = acted ? Visibility.Visible : Visibility.Collapsed;
        }
        _highlight = (RowHighlight)(-1);
        SetHighlight(highlight);
    }

    public void SetHighlight(RowHighlight highlight)
    {
        if (_kind is EntryKind.Section or EntryKind.EmptyFolder) return;
        if (highlight == _highlight) return;
        _highlight = highlight;
        var onAccent = highlight == RowHighlight.Emphasized;
        _title.Style = S(onAccent ? "RowTextOnAccent" : "RowText");
        _trailing.Style = S(onAccent ? "RowTextOnAccentSecondary" : "RowTextSecondary");
        _icon.Style = S(onAccent ? "RowIconOnAccent" : _kind == EntryKind.Folder ? "RowIconSecondary" : "RowIcon");
        _pin.Style = S(onAccent ? "RowIconOnAccent" : "RowIconPin");
        _bookmark.Style = S(onAccent ? "RowIconOnAccent" : "RowIconAccent");
        _acted.Style = S(onAccent ? "ActedBarOnAccent" : "ActedBar");
        ApplyFill();
    }

    private void ApplyFill()
    {
        var key = _highlight switch
        {
            RowHighlight.Emphasized => "RowFillAccent",
            RowHighlight.Idle => "RowFillIdle",
            _ when _hover && _kind is EntryKind.History or EntryKind.Bookmark or EntryKind.Folder => "RowFillHover",
            _ => "RowFillNone",
        };
        _fill.Style = S(key);
    }
}
