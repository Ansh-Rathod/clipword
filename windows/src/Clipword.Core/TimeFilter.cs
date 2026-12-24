using System.Globalization;

namespace Clipword.Core;

public enum TimeFilterKind
{
    Any, Today, Yesterday, Last7Days, Last30Days, ThisWeek, LastWeek, ThisMonth, LastMonth, Last3Months, ThisYear,
    /// <summary>Inclusive calendar days.</summary>
    Days,
}

/// <summary>Port of <c>HistoryTimeFilter</c>: limits history to clips copied in a preset period or a range of days.</summary>
public readonly record struct TimeFilter(TimeFilterKind Kind, DateTime From = default, DateTime To = default)
{
    public static readonly TimeFilter Any = new(TimeFilterKind.Any);

    /// <summary>Presets in menu order.</summary>
    public static readonly TimeFilter[] Presets =
    [
        new(TimeFilterKind.Today), new(TimeFilterKind.Yesterday), new(TimeFilterKind.ThisWeek), new(TimeFilterKind.LastWeek),
        new(TimeFilterKind.Last7Days), new(TimeFilterKind.Last30Days), new(TimeFilterKind.ThisMonth), new(TimeFilterKind.LastMonth),
        new(TimeFilterKind.Last3Months), new(TimeFilterKind.ThisYear),
    ];

    public bool IsActive => Kind != TimeFilterKind.Any;

    public static TimeFilter Spanning(DateTime from, DateTime to)
    {
        var a = from.Date;
        var b = to.Date;
        return new TimeFilter(TimeFilterKind.Days, a < b ? a : b, a < b ? b : a);
    }

    public string Label => Kind switch
    {
        TimeFilterKind.Any => "Any time",
        TimeFilterKind.Today => "Today",
        TimeFilterKind.Yesterday => "Yesterday",
        TimeFilterKind.Last7Days => "Last 7 days",
        TimeFilterKind.Last30Days => "Last 30 days",
        TimeFilterKind.ThisWeek => "This week",
        TimeFilterKind.LastWeek => "Last week",
        TimeFilterKind.ThisMonth => "This month",
        TimeFilterKind.LastMonth => "Last month",
        TimeFilterKind.Last3Months => "Last 3 months",
        TimeFilterKind.ThisYear => "This year",
        _ => From.Date == To.Date ? SectionTitle(From, DateTime.Now) : $"{ShortDate(From, DateTime.Now)}–{ShortDate(To, DateTime.Now)}",
    };

    public bool Contains(DateTime date) => Contains(date, DateTime.Now);

    public bool Contains(DateTime date, DateTime now)
    {
        var today = now.Date;
        switch (Kind)
        {
            case TimeFilterKind.Any: return true;
            case TimeFilterKind.Today: return date.Date == today;
            case TimeFilterKind.Yesterday: return date.Date == today.AddDays(-1);
            case TimeFilterKind.Last7Days: return date >= today.AddDays(-6);
            case TimeFilterKind.Last30Days: return date >= today.AddDays(-29);
            case TimeFilterKind.ThisWeek: return StartOfWeek(date) == StartOfWeek(now);
            case TimeFilterKind.LastWeek: return StartOfWeek(date) == StartOfWeek(now).AddDays(-7);
            case TimeFilterKind.ThisMonth: return date.Year == now.Year && date.Month == now.Month;
            case TimeFilterKind.LastMonth:
                var last = now.AddMonths(-1);
                return date.Year == last.Year && date.Month == last.Month;
            case TimeFilterKind.Last3Months: return date >= today.AddMonths(-3);
            case TimeFilterKind.ThisYear: return date.Year == now.Year;
            default:
                var day = date.Date;
                return day >= From.Date && day <= To.Date;
        }
    }

    public static DateTime StartOfWeek(DateTime date)
    {
        var first = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        var diff = (7 + (date.DayOfWeek - first)) % 7;
        return date.Date.AddDays(-diff);
    }

    /// <summary>"Today", "Yesterday", else "Monday, Dec 14" (plus the year when it isn't this year), in the user's locale.</summary>
    public static string SectionTitle(DateTime date, DateTime now)
    {
        var day = date.Date;
        if (day == now.Date) return "Today";
        if (day == now.Date.AddDays(-1)) return "Yesterday";
        var culture = CultureInfo.CurrentCulture;
        var text = $"{day.ToString("dddd", culture)}, {day.ToString(ShortMonthDayPattern(culture), culture)}";
        return day.Year == now.Year ? text : $"{text}, {day.Year}";
    }

    public static string ShortDate(DateTime date, DateTime now)
    {
        var culture = CultureInfo.CurrentCulture;
        var text = date.ToString(ShortMonthDayPattern(culture), culture);
        return date.Year == now.Year ? text : $"{text}, {date.Year}";
    }

    private static string? _pattern;
    private static string ShortMonthDayPattern(CultureInfo culture) =>
        _pattern ??= culture.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM");
}
