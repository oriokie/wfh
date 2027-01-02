using ClosedXML.Excel;

namespace Workforce;

/// <summary>Builds the monthly leave schedule workbook from live planner data.</summary>
public static class LeaveScheduleExport
{
    private static readonly string[] Months =
        ["January","February","March","April","May","June","July","August","September","October","November","December"];

    private static readonly (string Label, string Code, string Bg, string Fg)[] Legend =
    [
        ("Annual Leave (Full Day)", "L", "FFF0D4", "804B0D"),
        ("Annual Leave (Morning)", "L1", "FDE8C8", "8A4B08"),
        ("Annual Leave (Afternoon)", "L2", "FDE8C8", "8A4B08"),
        ("Sickness Leave (Full Day)", "S", "FDE2E1", "9B2C2C"),
        ("Sickness Leave (Morning)", "S1", "FDE2E1", "9B2C2C"),
        ("Sickness Leave (Afternoon)", "S2", "FDE2E1", "9B2C2C"),
        ("Maternity or Paternity", "P", "F3E8FA", "643087"),
        ("Compassionate Leave", "C", "F3E8FA", "643087"),
        ("Education", "T", "E7E4FF", "4338A8"),
        ("Work From Home", "W", "E5EEFF", "265398"),
        ("Public holiday", "H", "E8EEF2", "334155"),
        ("Work anniversary", "A", "DEF4EA", "12634C"),
        ("Birthday", "B", "FCE7F3", "9D174D")
    ];

    public static byte[] Write(State s, int year)
    {
        if (!s.Me.Admin && s.Me.Access is not ("Manager" or "Supervisor"))
            throw new RuleException("Managers and administrators can download the leave schedule.");
        if (year is < 2000 or > 2100) throw new RuleException("Choose a valid year.");
        using var book = new XLWorkbook();
        var units = s.Units.Where(u => s.Me.Admin || s.Me.Access == "Manager" || u.Id == s.Me.UnitId)
            .OrderBy(u => u.Name).ToList();
        for (int month = 1; month <= 12; month++)
            MonthSheet(book, s, year, month, units);
        YearSheet(book, s, year, units);
        using var output = new MemoryStream();
        book.SaveAs(output);
        return output.ToArray();
    }

    private static void MonthSheet(XLWorkbook book, State s, int year, int month, List<Unit> units)
    {
        var sheet = book.AddWorksheet(Months[month - 1]);
        var days = DateTime.DaysInMonth(year, month);
        sheet.ShowGridLines = false;
        sheet.Style.Font.FontName = "Calibri";
        sheet.Style.Font.FontSize = 10;
        sheet.Cell(1, 2).Value = Months[month - 1];
        sheet.Cell(1, 3).Value = $"Leave schedule · {year}";
        sheet.Range(1, 2, 1, 4).Style.Font.SetBold().Font.SetFontSize(16);
        int row = 3;
        foreach (var unit in units)
        {
            var people = s.People.Where(p => p.Active && !p.Admin && p.UnitId == unit.Id).OrderBy(p => p.Name).ToList();
            var manager = s.People.FirstOrDefault(p => p.Active && p.Access == "Manager")
                ?? s.People.FirstOrDefault(p => p.Active && p.Access == "Supervisor" && p.UnitId == unit.Id);
            sheet.Cell(row, 2).Value = unit.Name;
            sheet.Cell(row, 2).Style.Font.SetBold();
            for (int day = 1; day <= days; day++)
            {
                var date = new DateOnly(year, month, day);
                sheet.Cell(row, day + 2).Value = date.ToString("ddd");
                sheet.Cell(row + 1, day + 2).Value = day;
                StyleHead(sheet.Cell(row, day + 2), date);
                StyleHead(sheet.Cell(row + 1, day + 2), date);
            }
            string[] totals = ["Absence", "Leave", "Sick", "Other", "WFH", "Anniv.", "Birthday"];
            for (int i = 0; i < totals.Length; i++)
            {
                sheet.Cell(row, days + 3 + i).Value = totals[i];
                sheet.Cell(row, days + 3 + i).Style.Font.SetBold();
            }
            sheet.Cell(row, days + 11).Value = "Absence type";
            sheet.Cell(row, days + 12).Value = "Code";
            sheet.Cell(row + 2, 2).Value = "Manager:";
            sheet.Cell(row + 2, 3).Value = manager?.Name ?? "";
            int firstPerson = row + 3;
            for (int i = 0; i < people.Count; i++)
            {
                var person = people[i];
                int r = firstPerson + i;
                sheet.Cell(r, 2).Value = person.Name;
                decimal absence = 0, leave = 0, sick = 0, other = 0, wfh = 0;
                int ann = 0, birth = 0;
                for (int day = 1; day <= days; day++)
                {
                    var date = new DateOnly(year, month, day);
                    var code = LeaveCodes.Cell(s, person, date);
                    if (code is "L" or "L1" or "L2" or "S" or "S1" or "S2" or "P" or "C" or "T" && !LeaveCodes.Weekday(date))
                        code = "";
                    var cell = sheet.Cell(r, day + 2);
                    cell.Value = code;
                    Paint(cell, code, date, s.Rule(unit.Id, date)?.Closed == true);
                    absence += code switch
                    {
                        "L" or "S" or "P" or "C" or "T" or "W" => 1,
                        "L1" or "L2" or "S1" or "S2" => 0.5m,
                        _ => 0
                    };
                    leave += code == "L" ? 1 : code is "L1" or "L2" ? 0.5m : 0;
                    sick += code == "S" ? 1 : code is "S1" or "S2" ? 0.5m : 0;
                    other += code is "P" or "C" or "T" ? 1 : 0;
                    wfh += code == "W" ? 1 : 0;
                    if (code == "A") ann++;
                    if (code == "B") birth++;
                }
                sheet.Cell(r, days + 3).Value = absence;
                sheet.Cell(r, days + 4).Value = leave;
                sheet.Cell(r, days + 5).Value = sick;
                sheet.Cell(r, days + 6).Value = other;
                sheet.Cell(r, days + 7).Value = wfh;
                sheet.Cell(r, days + 8).Value = ann;
                sheet.Cell(r, days + 9).Value = birth;
            }
            for (int i = 0; i < Legend.Length; i++)
            {
                var item = Legend[i];
                sheet.Cell(row + 1 + i, days + 11).Value = item.Label;
                var code = sheet.Cell(row + 1 + i, days + 12);
                code.Value = item.Code;
                Paint(code, item.Code, new DateOnly(year, month, 1), item.Code == "H");
            }
            row = firstPerson + Math.Max(people.Count, Legend.Length) + 2;
        }
        sheet.Column(2).Width = 24;
        for (int day = 1; day <= days; day++) sheet.Column(day + 2).Width = 4.4;
        for (int i = 0; i < 7; i++) sheet.Column(days + 3 + i).Width = 9;
        sheet.Column(days + 11).Width = 28;
        sheet.Column(days + 12).Width = 8;
        sheet.SheetView.FreezeRows(4);
        sheet.SheetView.FreezeColumns(2);
        sheet.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        sheet.PageSetup.FitToPages(1, 0);
        sheet.PageSetup.PaperSize = XLPaperSize.A4Paper;
        sheet.PageSetup.SetRowsToRepeatAtTop(1, 4);
        sheet.PageSetup.Margins.SetLeft(0.4).SetRight(0.4).SetTop(0.5).SetBottom(0.5);
    }

    private static void YearSheet(XLWorkbook book, State s, int year, List<Unit> units)
    {
        var sheet = book.AddWorksheet("Yearly Total");
        sheet.ShowGridLines = false;
        sheet.Cell(1, 2).Value = year;
        sheet.Cell(1, 3).Value = "Leave summary";
        sheet.Range(1, 2, 1, 3).Style.Font.SetBold().Font.SetFontSize(16);
        string[] headers =
        [
            "Employee", "Unit", "Vacation Leave Taken", "Vacation Leave Allowance", "Carried forward",
            "Vacation Leave Remaining", "Sickness Leave", "Parental Leave", "Compassionate Leave",
            "Education", "Work From Home", "Work Anniversary", "Birthday", "Total Absences"
        ];
        for (int i = 0; i < headers.Length; i++)
        {
            sheet.Cell(3, i + 2).Value = headers[i];
            sheet.Cell(3, i + 2).Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#0D2A33"));
            sheet.Cell(3, i + 2).Style.Font.SetFontColor(XLColor.White);
        }
        int row = 4;
        foreach (var unit in units)
        {
            foreach (var item in LeaveSummary.Team(s, year, unit.Id))
            {
                sheet.Cell(row, 2).Value = item.Name;
                sheet.Cell(row, 3).Value = item.Unit;
                sheet.Cell(row, 4).Value = item.Taken;
                sheet.Cell(row, 5).Value = item.Allowance;
                sheet.Cell(row, 6).Value = item.CarriedForward;
                sheet.Cell(row, 7).Value = item.Remaining;
                sheet.Cell(row, 8).Value = item.Sick;
                sheet.Cell(row, 9).Value = item.Parental;
                sheet.Cell(row, 10).Value = item.Compassionate;
                sheet.Cell(row, 11).Value = item.Education;
                sheet.Cell(row, 12).Value = item.Wfh;
                sheet.Cell(row, 13).Value = item.Anniversaries;
                sheet.Cell(row, 14).Value = item.Birthdays;
                sheet.Cell(row, 15).Value = item.Absences;
                row++;
            }
        }
        sheet.SheetView.FreezeRows(3);
        sheet.SheetView.FreezeColumns(2);
        sheet.Columns(2, 15).AdjustToContents();
        sheet.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        sheet.PageSetup.FitToPages(1, 0);
        sheet.PageSetup.PaperSize = XLPaperSize.A4Paper;
    }

    private static void StyleHead(IXLCell cell, DateOnly date)
    {
        cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        cell.Style.Font.SetBold();
        if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#EEF2F4");
    }

    private static void Paint(IXLCell cell, string code, DateOnly date, bool holiday)
    {
        cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        if (holiday || code == "H")
        {
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF2");
            cell.Style.Font.FontColor = XLColor.FromHtml("#334155");
            return;
        }
        if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#F4F6F7");
        var match = Legend.FirstOrDefault(x => x.Code == code);
        if (match.Code == null) return;
        cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#" + match.Bg);
        cell.Style.Font.FontColor = XLColor.FromHtml("#" + match.Fg);
        cell.Style.Font.SetBold();
    }
}
