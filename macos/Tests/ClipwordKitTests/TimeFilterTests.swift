import XCTest
@testable import ClipwordKit

final class TimeFilterTests: XCTestCase {
    private var calendar: Calendar = {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC")!
        calendar.firstWeekday = 2 // Monday
        return calendar
    }()

    private func date(_ y: Int, _ m: Int, _ d: Int, _ h: Int = 12) -> Date {
        calendar.date(from: DateComponents(year: y, month: m, day: d, hour: h))!
    }

    func testPresetRanges() {
        let now = date(2026, 12, 16) // Wednesday
        func check(_ filter: HistoryTimeFilter, _ day: Date, _ expected: Bool, line: UInt = #line) {
            XCTAssertEqual(filter.contains(day, now: now, calendar: calendar), expected, "\(filter.label) \(day)", line: line)
        }
        check(.today, date(2026, 12, 16, 1), true)
        check(.today, date(2026, 12, 15), false)
        check(.thisWeek, date(2026, 12, 14), true)   // Monday
        check(.thisWeek, date(2026, 12, 13), false)  // Sunday, last week
        check(.lastWeek, date(2026, 12, 13), true)
        check(.lastWeek, date(2026, 12, 7), true)
        check(.lastWeek, date(2026, 12, 6), false)
        check(.last7Days, date(2026, 12, 10, 0), true)
        check(.last7Days, date(2026, 12, 9), false)
        check(.last30Days, date(2026, 11, 17, 0), true)
        check(.last30Days, date(2026, 11, 16), false)
        check(.thisMonth, date(2026, 12, 1), true)
        check(.thisMonth, date(2026, 11, 30), false)
        check(.lastMonth, date(2026, 11, 30), true)
        check(.lastMonth, date(2026, 11, 1), true)
        check(.lastMonth, date(2026, 10, 31), false)
        check(.last3Months, date(2026, 9, 16, 1), true)
        check(.last3Months, date(2026, 9, 15), false)
        check(.thisYear, date(2026, 1, 1), true)
        check(.thisYear, date(2025, 12, 31), false)
    }

    func testCustomRangeIsInclusive() {
        let filter = HistoryTimeFilter.spanning(date(2026, 12, 10), to: date(2026, 12, 3), calendar: calendar)
        XCTAssertTrue(filter.contains(date(2026, 12, 3, 0), calendar: calendar))
        XCTAssertTrue(filter.contains(date(2026, 12, 10, 23), calendar: calendar))
        XCTAssertFalse(filter.contains(date(2026, 12, 11, 0), calendar: calendar))
    }
}
