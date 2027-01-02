namespace Workforce;

public readonly record struct Holiday(DateOnly Date, string Name);

/// <summary>Kenya Public Holidays Act dates, with Sunday substitution.</summary>
public static class KenyaHolidays
{
    public static IReadOnlyList<Holiday> ForYear(int year)
    {
        if (year is < 1900 or > 9998) throw new RuleException("Choose a valid holiday year.");
        var easter = EasterSunday(year);
        var items = new List<Holiday>
        {
            new(new(year, 1, 1), "New Year's Day"),
            new(easter.AddDays(-2), "Good Friday"),
            new(easter.AddDays(1), "Easter Monday"),
            new(new(year, 5, 1), "Labour Day"),
            new(new(year, 6, 1), "Madaraka Day"),
            new(new(year, 10, 10), "Mazingira Day"),
            new(new(year, 10, 20), "Mashujaa Day"),
            new(new(year, 12, 12), "Jamhuri Day"),
            new(new(year, 12, 25), "Christmas Day"),
            new(new(year, 12, 26), "Boxing Day")
        };
        var observed = new List<Holiday>();
        foreach (var item in items.OrderBy(x => x.Date))
        {
            observed.Add(item);
            if (item.Date.DayOfWeek != DayOfWeek.Sunday) continue;
            var next = item.Date.AddDays(1);
            while (observed.Any(x => x.Date == next) || items.Any(x => x.Date == next))
                next = next.AddDays(1);
            observed.Add(new(next, item.Name + " (observed)"));
        }
        return observed.DistinctBy(x => x.Date).OrderBy(x => x.Date).ToList();
    }

    // Anonymous Gregorian algorithm.
    public static DateOnly EasterSunday(int year)
    {
        int a = year % 19, b = year / 100, c = year % 100;
        int d = b / 4, e = b % 4, f = (b + 8) / 25, g = (b - f + 1) / 3;
        int h = (19 * a + b - d - g + 15) % 30;
        int i = c / 4, k = c % 4, l = (32 + 2 * e + 2 * i - h - k) % 7;
        int m = (a + 11 * h + 22 * l) / 451;
        int month = (h + l - 7 * m + 114) / 31;
        int day = (h + l - 7 * m + 114) % 31 + 1;
        return new DateOnly(year, month, day);
    }
}
