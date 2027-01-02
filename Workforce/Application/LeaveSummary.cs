namespace Workforce;

public sealed record LeaveBalanceRow(
    string PersonId,
    string Name,
    string Unit,
    decimal Allowance,
    decimal CarriedForward,
    decimal Taken,
    decimal Remaining,
    decimal Sick,
    decimal Parental,
    decimal Compassionate,
    decimal Education,
    decimal Wfh,
    int Anniversaries,
    int Birthdays,
    decimal Absences);

public static class LeaveSummary
{
    public static decimal Taken(State s, string personId, string leaveType, int year) =>
        s.Requests.Where(r => r.PersonId == personId && r.Kind == "Leave" && r.Holds && !r.Emergency
            && LeaveCodes.Canonical(r.LeaveType) == LeaveCodes.Canonical(leaveType))
            .Sum(r => r.DaysIn(year));

    public static decimal Used(State s, string personId, Func<Request, bool> match, int year) =>
        s.Requests.Where(r => r.PersonId == personId && r.Holds && match(r)).Sum(r => r.DaysIn(year));

    public static LeaveBalanceRow For(State s, Person person, int year)
    {
        var annual = s.Accounts.FirstOrDefault(a => a.PersonId == person.Id && a.Year == year
            && LeaveCodes.Canonical(a.LeaveType) == LeaveCodes.Annual)
            ?? s.Accounts.FirstOrDefault(a => a.PersonId == person.Id && a.Year == year);
        var allowance = annual == null ? 0 : annual.Allowance > 0 ? annual.Allowance : Math.Max(0, annual.Days - annual.CarriedForward);
        var carried = annual?.CarriedForward ?? 0;
        var taken = annual == null ? 0 : Taken(s, person.Id, annual.LeaveType, year);
        var remaining = annual == null ? 0 : annual.Uncapped ? 0 : Bookings.Available(s, person.Id, annual.LeaveType, year);
        var sick = Used(s, person.Id, r => r.Kind == "Leave" && LeaveCodes.Canonical(r.LeaveType) == LeaveCodes.Sick, year);
        var parental = Used(s, person.Id, r => r.Kind == "Leave" && LeaveCodes.Canonical(r.LeaveType) == LeaveCodes.Parental, year);
        var compassionate = Used(s, person.Id, r => r.Kind == "Leave" && LeaveCodes.Canonical(r.LeaveType) == LeaveCodes.Compassionate, year);
        var education = Used(s, person.Id, r => r.Kind == "Leave" && LeaveCodes.Canonical(r.LeaveType) == LeaveCodes.Education, year);
        var wfh = Used(s, person.Id, r => r.Kind == "WFH", year);
        var yearStart = new DateOnly(year, 1, 1);
        var yearEnd = new DateOnly(year, 12, 31);
        var birthdays = person.Birthday is { } birthday && InYear(birthday, year) ? 1 : 0;
        var anniversaries = person.HiredOn is { } hired && hired.Year < year && InYear(hired, year) ? 1 : 0;
        var absences = taken + sick + parental + compassionate + education;
        return new(person.Id, person.Name, s.Unit(person.UnitId).Name, allowance, carried, taken, remaining,
            sick, parental, compassionate, education, wfh, anniversaries, birthdays, absences);
    }

    public static IReadOnlyList<LeaveBalanceRow> Team(State s, int year, string unitId = "")
    {
        var people = s.People.Where(p => p.Active && !p.Admin && (unitId == "" || p.UnitId == unitId))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase);
        return people.Select(p => For(s, p, year)).ToList();
    }

    private static bool InYear(DateOnly value, int year)
    {
        try { _ = new DateOnly(year, value.Month, value.Day); return true; }
        catch (ArgumentOutOfRangeException) { return value.Month == 2 && value.Day == 29; }
    }
}
