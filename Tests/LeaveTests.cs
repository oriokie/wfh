using ClosedXML.Excel;

namespace Workforce.Tests;

public class LeaveTests
{
    static State Fixture()
    {
        var s = new State { Now = new(2030, 3, 4, 11, 0, 0), Me = new Person { Id = "admin", Access = "Administrator", Active = true, Name = "Admin" } };
        s.Units.Add(new Unit { Id = "C", Name = "Clearing", WfhCap = 3, MinOffice = 0, MinStaff = 0, MaxAway = 8, Active = true });
        s.People.Add(s.Me);
        s.People.Add(new Person { Id = "ann", Name = "Ann Cole", UnitId = "C", Subject = "ann" });
        s.Accounts.Add(new LeaveAccount { PersonId = "ann", LeaveType = "Annual leave", Year = 2030, Days = 28, Allowance = 28, AsOf = s.Today });
        s.Me = s.Person("ann");
        return s;
    }

    [Fact]
    public void HalfDayLeaveUsesHalfAPlanningDay()
    {
        var s = Fixture();
        var day = new DateOnly(2030, 3, 11);
        Bookings.Submit(s, new(false, day, day, "Annual leave", Portion: "Morning"));
        Assert.Equal(27.5m, Bookings.Available(s, "ann", "Annual leave", 2030));
        Assert.Equal("L1", LeaveCodes.Code(s.Requests.Single(r => r.PersonId == "ann")));
    }

    [Fact]
    public void KenyaHolidaysIncludeEasterAndSundaySubstitution()
    {
        var holidays = KenyaHolidays.ForYear(2027);
        Assert.Contains(holidays, h => h.Date == new DateOnly(2027, 1, 1) && h.Name.Contains("New Year"));
        Assert.Contains(holidays, h => h.Date == new DateOnly(2027, 3, 26));
        Assert.Contains(holidays, h => h.Date == new DateOnly(2027, 3, 29));
        Assert.Contains(holidays, h => h.Date == new DateOnly(2027, 10, 11) && h.Name.Contains("observed"));
        Assert.Contains(holidays, h => h.Date == new DateOnly(2027, 12, 13));
        Assert.Contains(holidays, h => h.Date == new DateOnly(2027, 12, 27));
    }

    [Fact]
    public void YearlySummaryUsesAllowanceCarriedForwardAndTaken()
    {
        var s = Fixture();
        var account = s.Accounts.Single();
        account.CarriedForward = 4;
        account.Days = 32;
        s.Me = s.Person("ann");
        Bookings.Submit(s, new(false, new DateOnly(2030, 3, 11), new DateOnly(2030, 3, 12), "Annual leave"));
        var row = LeaveSummary.For(s, s.Person("ann"), 2030);
        Assert.Equal(28, row.Allowance);
        Assert.Equal(4, row.CarriedForward);
        Assert.Equal(2, row.Taken);
        Assert.Equal(30, row.Remaining);
    }

    [Fact]
    public void WorkbookImportCreatesPeopleBalancesAndDayCodes()
    {
        var s = Fixture();
        s.Me = s.Person("admin");
        using var book = new XLWorkbook();
        var january = book.AddWorksheet("January");
        january.Cell(1, 2).Value = 2030;
        january.Cell(4, 3).Value = 1;
        january.Cell(4, 4).Value = 2;
        january.Cell(4, 5).Value = 3;
        january.Cell(6, 2).Value = "Ann Cole";
        january.Cell(6, 3).Value = "H";
        january.Cell(6, 4).Value = "L";
        january.Cell(6, 5).Value = "W";
        january.Cell(7, 2).Value = "Ben Otieno";
        january.Cell(7, 4).Value = "L1";
        january.Cell(7, 5).Value = "B";
        var summary = book.AddWorksheet("Yearly Total");
        summary.Cell(3, 2).Value = "Clearing";
        summary.Cell(3, 4).Value = "Vacation Leave Allowance (Days)";
        summary.Cell(3, 5).Value = "Carried forward Vacation Leave Allowance (Days)";
        summary.Cell(4, 2).Value = "Ann Cole";
        summary.Cell(4, 4).Value = 28;
        summary.Cell(4, 5).Value = 2;
        summary.Cell(5, 2).Value = "Ben Otieno";
        summary.Cell(5, 4).Value = 28;
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        stream.Position = 0;
        var report = LeaveImport.Apply(s, stream, "C", "Workbook 2030");
        Assert.Equal(1, report.PeopleAdded);
        Assert.Contains(s.People, p => p.Name == "Ben Otieno");
        Assert.Equal(30, s.Accounts.Single(a => a.PersonId == "ann" && a.LeaveType == "Annual leave").Days);
        Assert.Contains(s.Requests, r => r.PersonId == "ann" && r.Kind == "Leave" && r.Dates.Contains(new DateOnly(2030, 1, 2)));
        Assert.Contains(s.Requests, r => r.PersonId == "ann" && r.Kind == "WFH" && r.Dates.Contains(new DateOnly(2030, 1, 3)));
        Assert.Contains(s.Rules, r => r.Date == new DateOnly(2030, 1, 1) && r.Closed);
        Assert.Equal(new DateOnly(2000, 1, 3), s.People.Single(p => p.Name == "Ben Otieno").Birthday);
        var half = s.Requests.Single(r => r.PersonId != "ann" && r.Kind == "Leave");
        Assert.Equal("Morning", half.Portion);
        Assert.Equal(0.5m, half.DaysIn(2030));
    }

    [Fact]
    public void LeaveIgnoresWeekendsAndImportIsIdempotent()
    {
        var s = Fixture();
        s.Me = s.Person("ann");
        var friday = new DateOnly(2030, 3, 8);
        var monday = new DateOnly(2030, 3, 11);
        Bookings.Submit(s, new(false, friday, monday, "Annual leave"));
        var leave = s.Requests.Single(r => r.Kind == "Leave");
        Assert.DoesNotContain(leave.Dates, d => d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);
        Assert.Equal(2, leave.DaysIn(2030));

        s.Me = s.Person("admin");
        using var book = new XLWorkbook();
        var january = book.AddWorksheet("January");
        january.Cell(1, 2).Value = 2030;
        january.Cell(4, 3).Value = 4;
        january.Cell(4, 4).Value = 5;
        january.Cell(6, 2).Value = "Ann Cole";
        january.Cell(6, 3).Value = "L";
        january.Cell(6, 4).Value = "L";
        using var first = new MemoryStream();
        book.SaveAs(first);
        first.Position = 0;
        var preview = LeaveImport.Preview(s, first, "C");
        Assert.Equal(0, preview.PeopleAdded);
        first.Position = 0;
        LeaveImport.Apply(s, first, "C", "First import");
        var count = s.Requests.Count;
        first.Position = 0;
        var again = LeaveImport.Apply(s, first, "C", "Second import");
        Assert.Equal(count, s.Requests.Count);
        Assert.Equal(0, again.BookingsAdded);
        Assert.True(again.BookingsSkipped > 0);
        Assert.DoesNotContain(s.Requests.Where(r => r.Kind == "Leave").SelectMany(r => r.Dates),
            d => d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);
    }

    [Fact]
    public void LeaveScheduleWorkbookUsesSyntheticNamesAndMonthSheets()
    {
        var s = Seed.Example(new DateTime(2027, 1, 6, 8, 0, 0, DateTimeKind.Utc));
        s.Me = s.Person("lee");
        var bytes = LeaveScheduleExport.Write(s, 2027);
        using var book = new XLWorkbook(new MemoryStream(bytes));
        Assert.Equal(13, book.Worksheets.Count);
        var january = book.Worksheet("January");
        Assert.Equal("January", january.Cell(1, 2).GetString());
        Assert.Contains("Manager", january.Cell(5, 2).GetString() + january.Cell(8, 2).GetString() + january.CellsUsed().Select(c => c.GetString()).First(v => v.StartsWith("Manager")));
        Assert.Contains(january.CellsUsed().Select(c => c.GetString()), v => v == "Maya Cole");
        Assert.DoesNotContain(january.CellsUsed().Select(c => c.GetString()), v => v.Contains("Orioki", StringComparison.OrdinalIgnoreCase));
        var yearly = book.Worksheet("Yearly Total");
        Assert.Contains("Allowance", yearly.Cell(3, 5).GetString());
        s.Me = s.Person("maya");
        Assert.Throws<RuleException>(() => LeaveScheduleExport.Write(s, 2027));
    }

    [Fact]
    public void CalendarApplicationWaitsForManagerApproval()
    {
        var s = Fixture();
        s.People.Add(new Person { Id = "boss", Name = "Bo Manager", UnitId = "C", Access = "Supervisor", Subject = "boss" });
        var day = new DateOnly(2030, 3, 11);
        var request = Bookings.Submit(s, new(false, day, day, "Annual leave", RequireReview: true));
        Assert.Equal("Pending review", request.Status);
        Assert.Equal("Pending", LeaveCodes.Tone(request));
        s.Me = s.Person("boss");
        Bookings.Review(s, request.Id, true, "Cover is in place.");
        Assert.Equal("Confirmed", s.Requests.Single(r => r.Id == request.Id).Status);
    }

    [Fact]
    public void LeaveScheduleFormulasRecalculateInLibreOffice()
    {
        var s = Fixture();
        s.Now = new DateTime(2027, 1, 6, 8, 0, 0);
        s.Accounts.Single().Year = 2027;
        s.Me = s.Person("admin");
        s.Requests.Add(new Request
        {
            PersonId = "ann", Kind = "Leave", LeaveType = "Annual leave", Portion = "Morning",
            Start = new DateOnly(2027, 1, 12), End = new DateOnly(2027, 1, 12),
            Dates = [new DateOnly(2027, 1, 12)], Status = "Planned"
        });
        var bytes = LeaveScheduleExport.Write(s, 2027);
        using (var book = new XLWorkbook(new MemoryStream(bytes)))
        {
            var january = book.Worksheet("January");
            var mayaRow = january.CellsUsed().First(c => c.GetString() == "Ann Cole").Address.RowNumber;
            Assert.Contains("COUNTIF", january.Cell(mayaRow, 34).FormulaA1);
            Assert.Contains("/2", january.Cell(mayaRow, 35).FormulaA1);
            Assert.True(january.Protection.IsProtected);
            Assert.False(january.Cell(mayaRow, 14).Style.Protection.Locked);
            var yearly = book.Worksheet("Yearly Total");
            Assert.Contains("January", yearly.Cell(4, 4).FormulaA1);
            Assert.Equal("E4+F4-D4", yearly.Cell(4, 7).FormulaA1.Replace(" ", ""));
            Assert.False(yearly.Cell(4, 5).Style.Protection.Locked);
            Assert.False(yearly.Cell(4, 6).Style.Protection.Locked);
            Assert.True(yearly.Cell(4, 7).Style.Protection.Locked);
            Assert.Contains(january.DataValidations, v => v.AllowedValues == XLAllowedValues.List);
        }
        var dir = Path.Combine(Path.GetTempPath(), "wfh-leave-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var source = Path.Combine(dir, "leave.xlsx");
        File.WriteAllBytes(source, bytes);
        var soffice = new[] { "/usr/bin/soffice", "/usr/bin/libreoffice" }.FirstOrDefault(File.Exists)
            ?? throw new InvalidOperationException("LibreOffice is required to recalculate the leave workbook.");
        var start = new System.Diagnostics.ProcessStartInfo(soffice, $"--headless --calc --convert-to xlsx --outdir \"{dir}\" \"{source}\"")
        {
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var process = System.Diagnostics.Process.Start(start)!;
        process.WaitForExit(120000);
        Assert.Equal(0, process.ExitCode);
        var converted = Directory.GetFiles(dir, "*.xlsx").OrderByDescending(File.GetLastWriteTimeUtc).First();
        using var recalculated = new XLWorkbook(converted);
        var sheet = recalculated.Worksheet("January");
        var row = sheet.CellsUsed().First(c => c.GetString() == "Ann Cole").Address.RowNumber;
        Assert.Equal(0.5, sheet.Cell(row, 35).GetDouble());
        var total = recalculated.Worksheet("Yearly Total");
        var yearRow = total.CellsUsed().First(c => c.GetString() == "Ann Cole").Address.RowNumber;
        Assert.Equal(0.5, total.Cell(yearRow, 4).GetDouble());
        Assert.Equal(total.Cell(yearRow, 5).GetDouble() + total.Cell(yearRow, 6).GetDouble() - 0.5, total.Cell(yearRow, 7).GetDouble());
        Directory.Delete(dir, true);
    }

    [Fact]
    public void EmployeeCannotImportOrLoadHolidays()
    {
        var s = Fixture();
        using var stream = new MemoryStream();
        Assert.Throws<RuleException>(() => LeaveImport.Apply(s, stream, "C", "Nope"));
        Assert.Throws<RuleException>(() => LeaveImport.LoadKenyaHolidays(s, 2027, "Nope"));
    }
}
