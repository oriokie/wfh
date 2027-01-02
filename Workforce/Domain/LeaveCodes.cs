namespace Workforce;

/// <summary>Codes used on the Clearing and Item Processing monthly leave sheet.</summary>
public static class LeaveCodes
{
    public const string Annual = "Annual leave";
    public const string Sick = "Sick leave";
    public const string Parental = "Parental leave";
    public const string Compassionate = "Compassionate leave";
    public const string Education = "Education leave";

    public static readonly string[] TrackedTypes = [Annual, Sick, Parental, Compassionate, Education];

    public static bool Weekday(DateOnly day) => day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

    public static string Tone(Request request)
    {
        if (request.Status is "Pending review" or "Change requested") return "Pending";
        if (request.Kind == "WFH") return "WFH";
        if (request.HalfDay) return "Half";
        return Canonical(request.LeaveType) switch
        {
            Sick => "Sick",
            Education => "Education",
            Parental or Compassionate => "Other",
            _ => "Annual"
        };
    }

    public static string ToneLabel(string tone) => tone switch
    {
        "WFH" => "Work from home",
        "Half" => "Half-day leave",
        "Sick" => "Sick leave",
        "Education" => "Education",
        "Other" => "Other leave",
        "Holiday" => "Public holiday",
        "Pending" => "Pending approval",
        _ => "Annual leave"
    };

    public static bool Uncapped(string leaveType) =>
        leaveType is Sick or Parental or Compassionate or Education;

    public static string NormalizePortion(string? portion) =>
        portion is "Morning" or "Afternoon" ? portion : "Full";

    public static string Code(Request request)
    {
        if (request.Kind == "WFH") return "W";
        var half = request.Portion switch { "Morning" => "1", "Afternoon" => "2", _ => "" };
        return Canonical(request.LeaveType) switch
        {
            Annual => "L" + half,
            Sick => "S" + half,
            Parental => "P",
            Compassionate => "C",
            Education => "T",
            _ => "L" + half
        };
    }

    public static string Canonical(string leaveType)
    {
        var value = leaveType.Trim();
        if (value.Equals(Annual, StringComparison.OrdinalIgnoreCase) ||
            value.Contains("annual", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("vacation", StringComparison.OrdinalIgnoreCase))
            return Annual;
        if (value.Equals(Sick, StringComparison.OrdinalIgnoreCase) ||
            value.Contains("sick", StringComparison.OrdinalIgnoreCase))
            return Sick;
        if (value.Equals(Parental, StringComparison.OrdinalIgnoreCase) ||
            value.Contains("matern", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("patern", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("parent", StringComparison.OrdinalIgnoreCase))
            return Parental;
        if (value.Equals(Compassionate, StringComparison.OrdinalIgnoreCase) ||
            value.Contains("compassion", StringComparison.OrdinalIgnoreCase))
            return Compassionate;
        if (value.Equals(Education, StringComparison.OrdinalIgnoreCase) ||
            value.Contains("education", StringComparison.OrdinalIgnoreCase))
            return Education;
        return value;
    }

    public static bool TryParse(string? raw, out string kind, out string leaveType, out string portion)
    {
        kind = ""; leaveType = ""; portion = "Full";
        var code = (raw ?? "").Trim();
        if (code.Length == 0) return false;
        switch (code.ToUpperInvariant())
        {
            case "W": kind = "WFH"; return true;
            case "L": kind = "Leave"; leaveType = Annual; return true;
            case "L1": kind = "Leave"; leaveType = Annual; portion = "Morning"; return true;
            case "L2": kind = "Leave"; leaveType = Annual; portion = "Afternoon"; return true;
            case "S": kind = "Leave"; leaveType = Sick; return true;
            case "S1": kind = "Leave"; leaveType = Sick; portion = "Morning"; return true;
            case "S2": kind = "Leave"; leaveType = Sick; portion = "Afternoon"; return true;
            case "P": kind = "Leave"; leaveType = Parental; return true;
            case "C": kind = "Leave"; leaveType = Compassionate; return true;
            case "T": kind = "Leave"; leaveType = Education; return true;
            case "H": kind = "Holiday"; return true;
            case "A": kind = "Anniversary"; return true;
            case "B": kind = "Birthday"; return true;
            default: return false;
        }
    }

    public static string Cell(State state, Person person, DateOnly day)
    {
        if (state.Rule(person.UnitId, day)?.Closed == true) return "H";
        var hold = state.Requests.FirstOrDefault(r => r.PersonId == person.Id && r.Holds && r.Dates.Contains(day));
        if (hold != null) return Code(hold);
        if (person.Birthday is { } birthday && birthday.Month == day.Month && birthday.Day == day.Day) return "B";
        if (person.HiredOn is { } hired && hired.Month == day.Month && hired.Day == day.Day && hired.Year < day.Year) return "A";
        return "";
    }
}
