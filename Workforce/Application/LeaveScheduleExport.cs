using ClosedXML.Excel;

namespace Workforce;

/// <summary>Builds the monthly leave schedule workbook from live planner data, with offline formulas.</summary>
public static class LeaveScheduleExport
{
    public static readonly string[] Months =
        ["January","February","March","April","May","June","July","August","September","October","November","December"];

    public static readonly string[] Codes = ["L","L1","L2","S","S1","S2","P","C","T","W","H","A","B"];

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

    public sealed record PersonRow(string PersonId, string Name, string Unit, int MonthRow, int YearRow);

    public static byte[] Write(State s, int year)
    {
        if (!s.Me.Admin && s.Me.Access is not ("Manager" or "Supervisor"))
            throw new RuleException("Managers and administrators can download the leave schedule.");
        if (year is < 2000 or > 2100) throw new RuleException("Choose a valid year.");
        using var book = new XLWorkbook();
        var units = s.Units.Where(u => s.Me.Admin || s.Me.Access == "Manager" || u.Id == s.Me.UnitId)
            .OrderBy(u => u.Name).ToList();
        var rows = new List<PersonRow>();
        for (int month = 1; month <= 12; month++)
            rows.AddRange(MonthSheet(book, s, year, month, units, month == 1));
        YearSheet(book, s, year, rows);
        using var output = new MemoryStream();
        book.SaveAs(output);
        return output.ToArray();
    }

    private static List<PersonRow> MonthSheet(XLWorkbook book, State s, int year, int month, List<Unit> units, bool remember)
    {
        var sheet = book.AddWorksheet(Months[month - 1]);
        var days = DateTime.DaysInMonth(year, month);
        var lastDayCol = days + 2;
        sheet.ShowGridLines = false;
        sheet.Style.Font.FontName = "Calibri";
        sheet.Style.Font.FontSize = 10;
        sheet.Cell(1, 2).Value = Months[month - 1];
        sheet.Cell(1, 3).Value = $"Leave schedule · {year}";
        sheet.Range(1, 2, 1, 4).Style.Font.SetBold().Font.SetFontSize(16);
        var legend = sheet.Range(3, lastDayCol + 9, 3 + Codes.Length, lastDayCol + 10);
        for (int i = 0; i < Legend.Length; i++)
        {
            sheet.Cell(4 + i, lastDayCol + 9).Value = Legend[i].Label;
            sheet.Cell(4 + i, lastDayCol + 10).Value = Legend[i].Code;
        }
        sheet.Cell(3, lastDayCol + 9).Value = "Absence type";
        sheet.Cell(3, lastDayCol + 10).Value = "Code";

        var placed = new List<PersonRow>();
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
                sheet.Cell(row, lastDayCol + 1 + i).Value = totals[i];
                sheet.Cell(row, lastDayCol + 1 + i).Style.Font.SetBold();
            }
            sheet.Cell(row + 2, 2).Value = "Manager:";
            sheet.Cell(row + 2, 3).Value = manager?.Name ?? "";
            int firstPerson = row + 3;
            for (int i = 0; i < people.Count; i++)
            {
                var person = people[i];
                int r = firstPerson + i;
                sheet.Cell(r, 2).Value = person.Name;
                var first = sheet.Cell(r, 3).Address;
                var last = sheet.Cell(r, lastDayCol).Address;
                string span = $"{first}:{last}";
                for (int day = 1; day <= days; day++)
                {
                    var date = new DateOnly(year, month, day);
                    var code = LeaveCodes.Cell(s, person, date);
                    if (code is "L" or "L1" or "L2" or "S" or "S1" or "S2" or "P" or "C" or "T" && !LeaveCodes.Weekday(date))
                        code = "";
                    var cell = sheet.Cell(r, day + 2);
                    cell.Value = code;
                    cell.Style.Protection.SetLocked(false);
                    Paint(cell, code, date, s.Rule(unit.Id, date)?.Closed == true);
                }
                Formula(sheet.Cell(r, lastDayCol + 1), Absence(span));
                Formula(sheet.Cell(r, lastDayCol + 2), Half(span, "L"));
                Formula(sheet.Cell(r, lastDayCol + 3), Half(span, "S"));
                Formula(sheet.Cell(r, lastDayCol + 4), $"COUNTIF({span},\"P\")+COUNTIF({span},\"C\")+COUNTIF({span},\"T\")");
                Formula(sheet.Cell(r, lastDayCol + 5), $"COUNTIF({span},\"W\")+COUNTIF({span},\"w\")");
                Formula(sheet.Cell(r, lastDayCol + 6), $"COUNTIF({span},\"A\")");
                Formula(sheet.Cell(r, lastDayCol + 7), $"COUNTIF({span},\"B\")");
                if (remember) placed.Add(new(person.Id, person.Name, unit.Name, r, 0));
            }
            var codes = sheet.Range(firstPerson, 3, firstPerson + Math.Max(people.Count, 1) - 1, lastDayCol);
            if (people.Count > 0)
            {
                var validation = codes.CreateDataValidation();
                validation.List(sheet.Range(4, lastDayCol + 10, 3 + Codes.Length, lastDayCol + 10), true);
                validation.IgnoreBlanks = true;
                validation.InCellDropdown = true;
                foreach (var item in Legend)
                {
                    codes.AddConditionalFormat().WhenEquals(item.Code)
                        .Fill.SetBackgroundColor(XLColor.FromHtml("#" + item.Bg))
                        .Font.SetFontColor(XLColor.FromHtml("#" + item.Fg));
                }
            }
            row = firstPerson + Math.Max(people.Count, Legend.Length) + 2;
        }
        sheet.Column(2).Width = 24;
        for (int day = 1; day <= days; day++) sheet.Column(day + 2).Width = 4.4;
        for (int i = 0; i < 7; i++) sheet.Column(lastDayCol + 1 + i).Width = 9;
        sheet.Column(lastDayCol + 9).Width = 28;
        sheet.Column(lastDayCol + 10).Width = 8;
        sheet.SheetView.FreezeRows(4);
        sheet.SheetView.FreezeColumns(2);
        sheet.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        sheet.PageSetup.FitToPages(1, 0);
        sheet.PageSetup.PaperSize = XLPaperSize.A4Paper;
        sheet.PageSetup.SetRowsToRepeatAtTop(1, 4);
        sheet.PageSetup.Margins.SetLeft(0.4).SetRight(0.4).SetTop(0.5).SetBottom(0.5);
        sheet.Protect();
        return placed;
    }

    private static void YearSheet(XLWorkbook book, State s, int year, List<PersonRow> rows)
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
        foreach (var item in rows)
        {
            var summary = LeaveSummary.For(s, s.Person(item.PersonId), year);
            sheet.Cell(row, 2).Value = item.Name;
            sheet.Cell(row, 3).Value = item.Unit;
            Formula(sheet.Cell(row, 4), MonthSum(year, item.MonthRow, 2));
            var allowance = sheet.Cell(row, 5);
            allowance.Value = summary.Allowance;
            allowance.Style.Protection.SetLocked(false);
            var carried = sheet.Cell(row, 6);
            carried.Value = summary.CarriedForward;
            carried.Style.Protection.SetLocked(false);
            Formula(sheet.Cell(row, 7), $"E{row}+F{row}-D{row}");
            Formula(sheet.Cell(row, 8), MonthSum(year, item.MonthRow, 3));
            Formula(sheet.Cell(row, 9), MonthCount(year, item.MonthRow, "P"));
            Formula(sheet.Cell(row, 10), MonthCount(year, item.MonthRow, "C"));
            Formula(sheet.Cell(row, 11), MonthCount(year, item.MonthRow, "T"));
            Formula(sheet.Cell(row, 12), MonthSum(year, item.MonthRow, 5));
            Formula(sheet.Cell(row, 13), MonthSum(year, item.MonthRow, 6));
            Formula(sheet.Cell(row, 14), MonthSum(year, item.MonthRow, 7));
            Formula(sheet.Cell(row, 15), $"D{row}+H{row}+I{row}+J{row}+K{row}");
            row++;
        }
        sheet.SheetView.FreezeRows(3);
        sheet.SheetView.FreezeColumns(2);
        sheet.Columns(2, 15).AdjustToContents();
        sheet.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        sheet.PageSetup.FitToPages(1, 0);
        sheet.PageSetup.PaperSize = XLPaperSize.A4Paper;
        sheet.Protect();
    }

    private static string MonthSum(int year, int monthRow, int totalOffset) =>
        string.Join("+", Months.Select((month, i) =>
        {
            int days = DateTime.DaysInMonth(year, i + 1);
            return $"'{month}'!{ColumnName(days + 2 + totalOffset)}{monthRow}";
        }));

    private static string MonthCount(int year, int monthRow, string code) =>
        string.Join("+", Months.Select((month, i) =>
        {
            int days = DateTime.DaysInMonth(year, i + 1);
            return $"COUNTIF('{month}'!C{monthRow}:{ColumnName(days + 2)}{monthRow},\"{code}\")";
        }));

    private static string ColumnName(int column)
    {
        var name = "";
        while (column > 0)
        {
            column--;
            name = (char)('A' + column % 26) + name;
            column /= 26;
        }
        return name;
    }

    private static string Half(string span, string code) =>
        $"COUNTIF({span},\"{code}\")+(COUNTIF({span},\"{code}1\")+COUNTIF({span},\"{code}2\"))/2";

    private static string Absence(string span) =>
        $"{Half(span, "L")}+{Half(span, "S")}+COUNTIF({span},\"P\")+COUNTIF({span},\"C\")+COUNTIF({span},\"T\")+COUNTIF({span},\"W\")+COUNTIF({span},\"w\")";

    private static void Formula(IXLCell cell, string formula)
    {
        cell.FormulaA1 = formula;
        cell.Style.Protection.SetLocked(true);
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
