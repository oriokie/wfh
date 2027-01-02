using ClosedXML.Excel;

namespace Workforce;

public sealed record ImportReport(int PeopleAdded, int PeopleMatched, int AccountsUpdated, int BookingsAdded, int BookingsUpdated, int BookingsSkipped, int HolidaysAdded, int HolidaysSkipped, int OccasionsUpdated, IReadOnlyList<string> Notes)
{
    public string Summary =>
        $"{PeopleAdded} people added, {PeopleMatched} matched, {AccountsUpdated} accounts, {BookingsAdded} bookings added, {BookingsUpdated} updated, {BookingsSkipped} unchanged, {HolidaysAdded} holidays added, {HolidaysSkipped} already present, {OccasionsUpdated} birthdays or anniversaries.";
}

/// <summary>Reads the Clearing and Item Processing yearly leave workbook. The file is never stored.</summary>
public static class LeaveImport
{
    private static readonly string[] Months =
        ["January","February","March","April","May","June","July","August","September","October","November","December"];

    public static ImportReport Preview(State s, Stream workbook, string unitId) =>
        Apply(Clone(s), workbook, unitId, "Preview", dryRun: true);

    public static ImportReport Apply(State s, Stream workbook, string unitId, string reason, bool dryRun = false)
    {
        if (!s.Me.Admin) throw new RuleException("Administrator access is required.");
        if (!dryRun && (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 300))
            throw new RuleException("Give the change reason or reconciliation reference, up to 300 characters.");
        s.Unit(unitId);
        using var book = new XLWorkbook(workbook);
        var notes = new List<string>();
        int peopleAdded = 0, peopleMatched = 0, accounts = 0, bookings = 0, bookingsUpdated = 0, bookingsSkipped = 0, holidays = 0, holidaysSkipped = 0, occasions = 0;
        var year = YearOf(book) ?? s.Today.Year;
        var names = new Dictionary<string, Person>(StringComparer.OrdinalIgnoreCase);

        foreach (var monthName in Months)
        {
            var sheet = book.Worksheets.FirstOrDefault(w => w.Name.Equals(monthName, StringComparison.OrdinalIgnoreCase));
            if (sheet == null) continue;
            var month = Array.IndexOf(Months, monthName) + 1;
            var days = DayColumns(sheet);
            if (days.Count == 0) { notes.Add($"{monthName}: no day columns found."); continue; }
            foreach (var row in EmployeeRows(sheet))
            {
                var person = EnsurePerson(s, names, row.Name, unitId, ref peopleAdded, ref peopleMatched);
                foreach (var (column, dayNumber) in days)
                {
                    DateOnly date;
                    try { date = new DateOnly(year, month, dayNumber); }
                    catch (ArgumentOutOfRangeException) { continue; }
                    var raw = sheet.Cell(row.Row, column).GetFormattedString();
                    if (!LeaveCodes.TryParse(raw, out var kind, out var leaveType, out var portion)) continue;
                    switch (kind)
                    {
                        case "Holiday":
                            if (EnsureHoliday(s, date, "Public holiday") == 1) holidays++;
                            else holidaysSkipped++;
                            break;
                        case "Birthday":
                            if (person.Birthday is null || person.Birthday.Value.Month != month || person.Birthday.Value.Day != dayNumber)
                            {
                                person.Birthday = new DateOnly(2000, month, dayNumber == 29 && month == 2 ? 28 : dayNumber);
                                occasions++;
                            }
                            break;
                        case "Anniversary":
                            if (person.HiredOn is null || person.HiredOn.Value.Month != month || person.HiredOn.Value.Day != dayNumber)
                            {
                                person.HiredOn = new DateOnly(Math.Max(1900, year - 1), month, dayNumber == 29 && month == 2 ? 28 : dayNumber);
                                occasions++;
                            }
                            break;
                        case "WFH":
                        case "Leave":
                            switch (EnsureBooking(s, person, date, kind, leaveType, portion, notes))
                            {
                                case 1: bookings++; break;
                                case 2: bookingsUpdated++; break;
                                default: bookingsSkipped++; break;
                            }
                            break;
                    }
                }
            }
        }

        var summary = book.Worksheets.FirstOrDefault(w => w.Name.Contains("Year", StringComparison.OrdinalIgnoreCase));
        if (summary != null)
        {
            foreach (var row in SummaryRows(summary))
            {
                var person = EnsurePerson(s, names, row.Name, unitId, ref peopleAdded, ref peopleMatched);
                accounts += UpsertAnnual(s, person, year, row.Allowance, row.CarriedForward);
                EnsureTracked(s, person, year, LeaveCodes.Sick);
                EnsureTracked(s, person, year, LeaveCodes.Parental);
                EnsureTracked(s, person, year, LeaveCodes.Compassionate);
                EnsureTracked(s, person, year, LeaveCodes.Education);
            }
        }
        else
        {
            foreach (var person in names.Values)
            {
                if (!s.Accounts.Any(a => a.PersonId == person.Id && a.Year == year && LeaveCodes.Canonical(a.LeaveType) == LeaveCodes.Annual))
                    accounts += UpsertAnnual(s, person, year, 28, 0);
                foreach (var type in LeaveCodes.TrackedTypes.Skip(1)) EnsureTracked(s, person, year, type);
            }
        }

        foreach (var holiday in KenyaHolidays.ForYear(year))
        {
            if (EnsureHoliday(s, holiday.Date, holiday.Name) == 1) holidays++;
            else holidaysSkipped++;
        }

        if (!dryRun)
            s.Audit("Leave workbook imported",
                $"{year} · {peopleAdded} people · {accounts} accounts · {bookings} bookings · {holidays} holidays · {reason.Trim()}");
        return new(peopleAdded, peopleMatched, accounts, bookings, bookingsUpdated, bookingsSkipped, holidays, holidaysSkipped, occasions, notes);
    }

    private static State Clone(State s) => new()
    {
        Policy = Administration.Copy(s.Policy), Me = s.Me, Now = s.Now, UtcNow = s.UtcNow,
        Units = s.Units.Select(Administration.Copy).ToList(),
        People = s.People.Select(Administration.Copy).ToList(),
        Rules = s.Rules.Select(Administration.Copy).ToList(),
        Accounts = s.Accounts.Select(Administration.Copy).ToList(),
        Requests = s.Requests.Select(Administration.Copy).ToList()
    };

    public static byte[] SummaryWorkbook(State s, int year, string unitId = "")
    {
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet("Yearly Total");
        sheet.Cell(1, 1).Value = year;
        sheet.Cell(1, 2).Value = "Leave summary";
        string[] headers =
        [
            "Employee", "Vacation Leave Taken", "Vacation Leave Allowance", "Carried forward",
            "Vacation Leave Remaining", "Sickness Leave", "Parental Leave", "Compassionate Leave",
            "Education", "Work From Home", "Work Anniversary", "Birthday", "Total Absences"
        ];
        for (int i = 0; i < headers.Length; i++) sheet.Cell(3, i + 1).Value = headers[i];
        var rows = LeaveSummary.Team(s, year, unitId);
        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            sheet.Cell(r + 4, 1).Value = row.Name;
            sheet.Cell(r + 4, 2).Value = row.Taken;
            sheet.Cell(r + 4, 3).Value = row.Allowance;
            sheet.Cell(r + 4, 4).Value = row.CarriedForward;
            sheet.Cell(r + 4, 5).Value = row.Remaining;
            sheet.Cell(r + 4, 6).Value = row.Sick;
            sheet.Cell(r + 4, 7).Value = row.Parental;
            sheet.Cell(r + 4, 8).Value = row.Compassionate;
            sheet.Cell(r + 4, 9).Value = row.Education;
            sheet.Cell(r + 4, 10).Value = row.Wfh;
            sheet.Cell(r + 4, 11).Value = row.Anniversaries;
            sheet.Cell(r + 4, 12).Value = row.Birthdays;
            sheet.Cell(r + 4, 13).Value = row.Absences;
        }
        sheet.Columns().AdjustToContents();
        using var output = new MemoryStream();
        book.SaveAs(output);
        return output.ToArray();
    }

    public static int LoadKenyaHolidays(State s, int year, string reason)
    {
        if (!s.Me.Admin) throw new RuleException("Administrator access is required.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 300)
            throw new RuleException("Give the change reason or reconciliation reference, up to 300 characters.");
        int added = 0;
        foreach (var holiday in KenyaHolidays.ForYear(year))
            added += EnsureHoliday(s, holiday.Date, holiday.Name);
        s.Audit("Kenya holidays loaded", $"{year} · {added} dates · {reason.Trim()}");
        return added;
    }

    private static int? YearOf(XLWorkbook book)
    {
        foreach (var sheet in book.Worksheets)
        {
            foreach (var cell in sheet.CellsUsed().Take(12))
            {
                if (cell.TryGetValue(out int year) && year is >= 2000 and <= 2100) return year;
                if (int.TryParse(cell.GetFormattedString(), out year) && year is >= 2000 and <= 2100) return year;
            }
        }
        return null;
    }

    private static Dictionary<int, int> DayColumns(IXLWorksheet sheet)
    {
        var best = new Dictionary<int, int>();
        var last = sheet.LastColumnUsed()?.ColumnNumber() ?? 0;
        for (int row = 1; row <= 6; row++)
        {
            var days = new Dictionary<int, int>();
            for (int column = 1; column <= last; column++)
            {
                if (sheet.Cell(row, column).TryGetValue(out int day) && day is >= 1 and <= 31)
                    days[column] = day;
                else if (int.TryParse(sheet.Cell(row, column).GetFormattedString(), out day) && day is >= 1 and <= 31)
                    days[column] = day;
            }
            if (days.Count > best.Count) best = days;
        }
        return best;
    }

    private static List<(int Row, string Name)> EmployeeRows(IXLWorksheet sheet)
    {
        var rows = new List<(int, string)>();
        var last = sheet.LastRowUsed()?.RowNumber() ?? 0;
        for (int row = 5; row <= last; row++)
        {
            var name = sheet.Cell(row, 2).GetFormattedString().Trim();
            if (name.Length == 0) name = sheet.Cell(row, 1).GetFormattedString().Trim();
            if (name.Length == 0 || name.StartsWith("Manager", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Total", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Absence", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Employee 19", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Employee 20", StringComparison.OrdinalIgnoreCase) ||
                Months.Contains(name, StringComparer.OrdinalIgnoreCase) ||
                name.Contains("Clearing", StringComparison.OrdinalIgnoreCase))
                continue;
            if (name.Length > 120) continue;
            rows.Add((row, name));
        }
        return rows;
    }

    private static List<(string Name, decimal Allowance, decimal CarriedForward)> SummaryRows(IXLWorksheet sheet)
    {
        var rows = new List<(string, decimal, decimal)>();
        var last = sheet.LastRowUsed()?.RowNumber() ?? 0;
        int nameCol = 2, allowanceCol = 4, carriedCol = 5;
        for (int row = 1; row <= 5; row++)
        {
            for (int column = 1; column <= 16; column++)
            {
                var text = sheet.Cell(row, column).GetFormattedString();
                if (text.Contains("Allowance", StringComparison.OrdinalIgnoreCase) &&
                    !text.Contains("Carried", StringComparison.OrdinalIgnoreCase)) allowanceCol = column;
                if (text.Contains("Carried", StringComparison.OrdinalIgnoreCase)) carriedCol = column;
            }
        }
        for (int row = 4; row <= last; row++)
        {
            var name = sheet.Cell(row, nameCol).GetFormattedString().Trim();
            if (name.Length == 0) name = sheet.Cell(row, 1).GetFormattedString().Trim();
            if (name.Length == 0 || name.StartsWith("Employee 19") || name.StartsWith("Employee 20") ||
                name.Contains("Clearing", StringComparison.OrdinalIgnoreCase))
                continue;
            rows.Add((name, Number(sheet.Cell(row, allowanceCol), 28), Number(sheet.Cell(row, carriedCol), 0)));
        }
        return rows;
    }

    private static decimal Number(IXLCell cell, decimal fallback)
    {
        if (cell.TryGetValue(out double value)) return (decimal)value;
        return decimal.TryParse(cell.GetFormattedString(), out var parsed) ? parsed : fallback;
    }

    public static string NormalizeName(string name) =>
        string.Join(" ", name.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static Person EnsurePerson(State s, Dictionary<string, Person> names, string name, string unitId, ref int added, ref int matched)
    {
        var key = NormalizeName(name);
        if (names.TryGetValue(key, out var known)) return known;
        var existing = s.People.FirstOrDefault(p => NormalizeName(p.Name).Equals(key, StringComparison.OrdinalIgnoreCase));
        if (existing != null) { names[key] = existing; matched++; return existing; }
        var person = new Person
        {
            Name = key, UnitId = unitId, Subject = Person.NewLocalSubject(), Access = "Employee",
            Active = true, WfhEligible = true
        };
        s.People.Add(person);
        names[key] = person;
        added++;
        return person;
    }

    private static int UpsertAnnual(State s, Person person, int year, decimal allowance, decimal carried)
    {
        var account = s.Accounts.FirstOrDefault(a => a.PersonId == person.Id && a.Year == year &&
            LeaveCodes.Canonical(a.LeaveType) == LeaveCodes.Annual);
        if (account == null)
        {
            s.Accounts.Add(account = new LeaveAccount
            {
                PersonId = person.Id, LeaveType = LeaveCodes.Annual, Year = year, AsOf = s.Today
            });
        }
        if (account.Allowance == allowance && account.CarriedForward == carried && account.Days == allowance + carried)
            return 0;
        account.Allowance = allowance;
        account.CarriedForward = carried;
        account.Days = allowance + carried;
        account.Uncapped = false;
        account.AsOf = s.Today;
        return 1;
    }

    private static void EnsureTracked(State s, Person person, int year, string leaveType)
    {
        if (s.Accounts.Any(a => a.PersonId == person.Id && a.Year == year &&
            LeaveCodes.Canonical(a.LeaveType) == leaveType)) return;
        s.Accounts.Add(new LeaveAccount
        {
            PersonId = person.Id, LeaveType = leaveType, Year = year, Days = 0, Uncapped = true, AsOf = s.Today
        });
    }

    private static int EnsureHoliday(State s, DateOnly date, string name)
    {
        var existing = s.Rules.FirstOrDefault(r => r.UnitId == "" && r.Date == date);
        if (existing != null)
        {
            if (!existing.Closed) { existing.Closed = true; existing.Open = false; existing.Name = name; return 1; }
            return 0;
        }
        s.Rules.Add(new DayRule { Date = date, Name = name, Closed = true, UnitId = "" });
        return 1;
    }

    private static int EnsureBooking(State s, Person person, DateOnly date, string kind, string leaveType, string portion, List<string> notes)
    {
        if (s.Rule(person.UnitId, date)?.Closed == true) return 0;
        if (kind == "Leave" && !LeaveCodes.Weekday(date)) return 0;
        var existing = s.Requests.FirstOrDefault(r => r.PersonId == person.Id && r.Holds && r.Dates.Contains(date));
        if (existing != null)
        {
            var same = existing.Kind == kind &&
                (kind == "WFH" || LeaveCodes.Canonical(existing.LeaveType) == LeaveCodes.Canonical(leaveType) &&
                    LeaveCodes.NormalizePortion(existing.Portion) == portion);
            if (same) return 0;
            SplitDay(s, existing, date);
            AddBooking(s, person, date, kind, leaveType, portion);
            return 2;
        }
        if (kind == "Leave" ? !s.LeaveDay(person, date) : !s.Working(person, date))
        {
            notes.Add($"{person.Name} · {date:d MMM yyyy} is outside the working calendar.");
            return 0;
        }
        AddBooking(s, person, date, kind, leaveType, portion);
        return 1;
    }

    private static void SplitDay(State s, Request existing, DateOnly date)
    {
        existing.Dates = existing.Dates.Where(d => d != date).ToList();
        if (existing.Dates.Count == 0)
        {
            existing.Status = "Cancelled";
            existing.ClosedAt = s.Now;
            return;
        }
        existing.Start = existing.Dates.Min();
        existing.End = existing.Dates.Max();
    }

    private static void AddBooking(State s, Person person, DateOnly date, string kind, string leaveType, string portion)
    {
        s.Requests.Add(new Request
        {
            PersonId = person.Id, Kind = kind, LeaveType = kind == "WFH" ? "" : leaveType, Portion = portion,
            Start = date, End = date, Dates = [date], Status = kind == "WFH" ? "Confirmed" : "Planned",
            Sequence = ++s.Policy.NextSequence, SubmittedAt = s.Now, AllocatedAt = s.Now,
            PolicyVersion = s.Policy.Version, Resolution = "Imported from the leave workbook."
        });
    }
}
