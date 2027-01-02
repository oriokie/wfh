using System.Text.Json;

namespace Workforce;

/// <summary>Stage a single change against the current snapshot. A simulation never edits the live objects.</summary>
public static class Administration
{
    public static T Copy<T>(T entity) where T : Entity =>
        (T)JsonSerializer.Deserialize(JsonSerializer.Serialize(entity, entity.GetType()), entity.GetType())!;

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new RuleException(message);
    }

    private static void Authorize(State s) =>
        Require(s.Me.Admin && s.Person(s.Me.Id).Admin, "Administrator access is required.");

    public static string Simulate(State s, Entity candidate, bool remove = false)
    {
        var trial = Stage(s, candidate, remove);
        if (candidate is LeaveAccount account)
        {
            var balance = Bookings.Available(trial, account.PersonId, account.LeaveType, account.Year);
            return $"{balance:0.##} planning days available after existing reservations. No reservations will be deleted.";
        }
        var date = candidate is DayRule rule ? rule.Date : s.Today.AddDays(7);
        if (!trial.Units.Any(u => u.Active)) return "Setup only. No unit is active for bookings.";
        var capacity = Scheduling.Week(trial, date);
        var week = State.Monday(date);
        return $"Week of {week:d MMM yyyy} · " + (capacity.Error ??
            $"{capacity.Served} of {capacity.Eligible} eligible staff can be placed on WFH. " +
            (capacity.Served < capacity.Eligible
                ? capacity.Optimal ? "Capacity is insufficient. Review limits and skills." : "Full entitlement has not been proven."
                : "The whole team can be accommodated."));
    }

    public static void Apply(State s, Entity candidate, string reason, int expectedVersion, bool remove = false)
    {
        Authorize(s);
        Require(s.Policy.Version == expectedVersion, "The policy changed. Reopen this record before applying it.");
        Require(!string.IsNullOrWhiteSpace(reason) && reason.Trim().Length <= 300,
            "Give the change reason or reconciliation reference, up to 300 characters.");
        var trial = Stage(s, candidate, remove);
        var before = Summary(s, candidate);
        var after = Summary(trial, candidate);
        var policy = s.Policy;
        if (candidate is Policy)
        {
            policy.Zone = trial.Policy.Zone;
            policy.ManagerExceptions = trial.Policy.ManagerExceptions;
            policy.LeaveUrl = trial.Policy.LeaveUrl;
            policy.LeaveReview = trial.Policy.LeaveReview;
            policy.PublicationReview = trial.Policy.PublicationReview;
            policy.ReviewHours = trial.Policy.ReviewHours;
            policy.HistoryWeeks = trial.Policy.HistoryWeeks;
            policy.RotationWeeks = trial.Policy.RotationWeeks;
            policy.PreferRotation = trial.Policy.PreferRotation;
            policy.ReleaseDays = trial.Policy.ReleaseDays;
            policy.WindowDays = trial.Policy.WindowDays;
            policy.DailyCap = trial.Policy.DailyCap;
        }
        s.People = trial.People;
        s.Me = s.Person(s.Me.Id);
        s.Units = trial.Units;
        s.Roles = trial.Roles;
        s.Rules = trial.Rules;
        s.Accounts = trial.Accounts;
        policy.Version++;
        s.Audit($"{candidate.GetType().Name} {(remove ? "removed" : "updated")}",
            $"{candidate.Id} · {before} → {after} · {reason.Trim()}");
        if (candidate is LeaveAccount balance)
            s.Notify(balance.PersonId, $"Your {balance.Year} planning balance has been reconciled. Check your available days.");
        if (candidate is Person person && person.Id != s.Me.Id)
            s.Notify(person.Id, "Your work profile changed. Check your access, availability and bookings.");
        Bookings.Promote(s);
    }

    private static string Summary(State s, Entity target)
    {
        var found = target switch
        {
            Policy => (Entity)s.Policy,
            Unit => s.Units.Find(x => x.Id == target.Id),
            Person => s.People.Find(x => x.Id == target.Id),
            Role => s.Roles.Find(x => x.Id == target.Id),
            DayRule => s.Rules.Find(x => x.Id == target.Id),
            LeaveAccount => s.Accounts.Find(x => x.Id == target.Id),
            _ => null
        };
        return found switch
        {
            null => "No record",
            Person p => $"{p.UnitId}, {p.Access}, active {p.Active}, email sign-in {p.Email != null}, remote {p.WfhEligible}, days {string.Join(",", p.WorkDays)}, " +
                $"{p.Start}-{p.End}, limit {p.MaxMinutes}, skills {string.Join(",", p.Skills)}, valid to {p.QualifiedUntil}, birthday {p.Birthday}, hired {p.HiredOn}",
            LeaveAccount a => $"{a.Year} allocation {a.Days:0.##} (allowance {a.Allowance:0.##}, carried {a.CarriedForward:0.##}), as of {a.AsOf:yyyy-MM-dd}",
            Policy p => $"{p.Zone}, WFH {p.DailyCap}, window {p.WindowDays}, priority {p.HistoryWeeks}, release {p.ReleaseDays}, " +
                $"leave review {p.LeaveReview}, publication review {p.PublicationReview}, manager exceptions {p.ManagerExceptions}, due {p.ReviewHours}h, rotation {p.RotationWeeks}, prefer rotation {p.PreferRotation}, HR link {p.LeaveUrl}",
            _ => JsonSerializer.Serialize(found, found.GetType())
        };
    }

    private static State Stage(State s, Entity input, bool remove)
    {
        Authorize(s);
        Require(!remove || input is DayRule, "Only a calendar exception can be removed.");
        var target = Copy(input);
        var trial = new State
        {
            Me = s.Me, Now = s.Now, UtcNow = s.UtcNow, Policy = s.Policy,
            Units = [..s.Units], People = [..s.People], Roles = [..s.Roles], Rules = [..s.Rules],
            Tasks = s.Tasks, Duties = s.Duties, Requests = s.Requests, Accounts = [..s.Accounts]
        };
        var affected = new HashSet<string>();
        switch (target)
        {
            case Policy p:
                Require(p.Id == s.Policy.Id, "Unknown planning policy.");
                Require(p.DailyCap >= 0 && p.DailyCap <= 10000 && p.WindowDays is >= 1 and <= 365 &&
                    p.HistoryWeeks is >= 1 and <= 104 && p.RotationWeeks is >= 1 and <= 104 &&
                    p.ReleaseDays >= 1 && p.ReleaseDays < p.WindowDays && p.ReviewHours is >= 1 and <= 720,
                    "Check the daily cap, window, history, rotation, release and review limits.");
                Require(TimeZoneInfo.TryFindSystemTimeZoneById(p.Zone, out _), "Choose a valid department time zone.");
                Require(p.Zone == s.Policy.Zone || !s.Units.Any(u => FutureWork(s, u.Id)),
                    "Resolve open reservations and work assignments before changing the department time zone.");
                p.LeaveUrl = p.LeaveUrl.Trim();
                Require(p.LeaveUrl.Length == 0 || Uri.TryCreate(p.LeaveUrl, UriKind.Absolute, out var uri) &&
                    uri.Scheme == "https" && uri.UserInfo == "" && uri.Query == "" && uri.Fragment == "",
                    "Use a corporate HTTPS address without credentials, query parameters or fragments.");
                trial.Policy = p;
                if (p.DailyCap != s.Policy.DailyCap)
                    affected.UnionWith(s.Units.Where(u => u.Active).Select(u => u.Id));
                break;
            case Unit unit:
                unit.Name = Name(unit.Name);
                Require(!s.Units.Any(u => u.Id != unit.Id && Same(unit.Name, u.Name)), "Unit names must be unique.");
                Limits(unit.MinOffice, unit.MinStaff, unit.MaxAway, unit.WfhCap);
                if (!unit.Active)
                    Require(!FutureWork(s, unit.Id), "Resolve future reservations, reviews and assignments before pausing this unit.");
                Replace(trial.Units, unit);
                affected.Add(unit.Id);
                break;
            case Person person:
                var old = s.People.Find(x => x.Id == person.Id);
                person.Name = Name(person.Name);
                person.Subject = person.Subject.Trim();
                Require(person.Access is "Employee" or "Supervisor" or "Manager" or "Administrator", "Choose a valid access level.");
                Require(person.Id != s.Me.Id || person.Admin, "You cannot revoke your own administrative access.");
                person.Email = EmailSignIn.Normalize(person.Email) is { Length: > 0 } email ? email : null;
                Require(person.Email == null || ValidEmail(person.Email), "Enter a valid email address.");
                Require(person.Email == null || !s.People.Any(x => x.Id != person.Id && x.Email == person.Email), "This email address is already assigned.");
                if (old == null && person.Subject == "" && person.Email != null) person.Subject = Person.NewLocalSubject();
                else if (old == null || old.LocalOnly && old.Subject != person.Subject)
                {
                    Require(Guid.TryParse(person.Subject, out var entra), "Enter a valid Entra object ID or an email address.");
                    person.Subject = entra.ToString();
                }
                Require(old == null || old.LocalOnly || old.Subject == person.Subject, "Existing Entra IDs cannot be reassigned.");
                Require(!person.LocalOnly || person.Email != null, "This employee signs in by email. Enter an email address.");
                Require(!s.People.Any(x => x.Id != person.Id && Same(x.Subject, person.Subject)), "This identity is already assigned.");
                s.Unit(person.UnitId);
                Require(person.Start >= 0 && person.Start < person.End && person.End <= 1440 &&
                    person.MaxMinutes > 0 && person.MaxMinutes <= person.End - person.Start, "Check shift times and daily minutes.");
                Require(person.WorkDays.All(d => d is >= 0 and <= 6) &&
                    (person.WorkDays.Count > 0 || person.Access == "Administrator" && !person.WfhEligible),
                    "Choose scheduled workdays. An administrator without shifts cannot book WFH.");
                person.Skills = person.Skills.Select(Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (old != null)
                {
                    affected.Add(old.UnitId);
                    if (old.UnitId != person.UnitId || !person.Active && old.Active)
                        Require(!FutureWork(s, old.UnitId, old.Id), "Move or cancel this person's open commitments before changing their membership.");
                }
                Replace(trial.People, person);
                affected.Add(person.UnitId);
                break;
            case Role role:
                s.Unit(role.UnitId);
                role.Name = Name(role.Name);
                role.Skill = Name(role.Skill);
                Require(role.Skill.Split(',').All(value => !string.IsNullOrWhiteSpace(value)),
                    "Provide each required skill. Remove empty entries between commas.");
                Require(role.Count > 0 && role.Count <= 10000 && role.Start >= 0 && role.Start < role.End && role.End <= 1440,
                    "Provide positive staffing and a valid interval.");
                Require(role.Date.HasValue ? role.Date >= s.Today : role.Days.Count > 0 && role.Days.All(d => d is >= 0 and <= 6),
                    "Select recurring weekdays or one current or future date.");
                Require(!s.Roles.Any(r => r.Id == role.Id && r.UnitId != role.UnitId), "Roles cannot move between units.");
                Require(role.Incompatible.All(id => id != role.Id && s.Roles.Any(r => r.Id == id && r.UnitId == role.UnitId)),
                    "Choose other roles in the same unit for incompatible duties.");
                Require(!s.Duties.Any(d => d.RoleId == role.Id && d.Date >= s.Today && d.Status == "Published"),
                    "Revise published duties before editing this role.");
                Replace(trial.Roles, role);
                affected.Add(role.UnitId);
                break;
            case DayRule rule:
                rule.Name = Name(rule.Name);
                Require(rule.Date >= s.Today && !(rule.Open && rule.Closed), "Choose a current or future date and one calendar state.");
                if (rule.UnitId != "") s.Unit(rule.UnitId);
                Require(!s.Rules.Any(r => r.Id == rule.Id && (r.Date != rule.Date || r.UnitId != rule.UnitId)),
                    "Remove and recreate a dated rule to change its date or scope.");
                Require(!s.Rules.Any(r => r.Id != rule.Id && r.Date == rule.Date && r.UnitId == rule.UnitId),
                    "This date and scope already have a rule. Edit that rule instead.");
                Limits(rule.MinOffice, rule.MinStaff, rule.MaxAway, rule.WfhCap);
                if (remove) Require(trial.Rules.RemoveAll(r => r.Id == rule.Id) == 1, "Calendar rule not found.");
                else Replace(trial.Rules, rule);
                affected.UnionWith(s.Units.Where(u => rule.UnitId == "" || u.Id == rule.UnitId).Select(u => u.Id));
                break;
            case LeaveAccount account:
                s.Person(account.PersonId);
                account.LeaveType = Name(account.LeaveType);
                account.LeaveType = LeaveCodes.Canonical(account.LeaveType);
                if (account.Allowance > 0 || account.CarriedForward > 0)
                    account.Days = account.Allowance + account.CarriedForward;
                if (LeaveCodes.Uncapped(account.LeaveType)) account.Uncapped = true;
                Require(account.LeaveType.Length <= 80 && account.Year is >= 1900 and <= 9999 &&
                    account.AsOf != default && account.AsOf <= s.Today && account.Days is >= 0 and <= 100000 &&
                    account.Allowance is >= 0 and <= 100000 && account.CarriedForward is >= 0 and <= 100000 &&
                    decimal.Round(account.Days, 2) == account.Days && decimal.Round(account.Allowance, 2) == account.Allowance &&
                    decimal.Round(account.CarriedForward, 2) == account.CarriedForward,
                    "Check allocation, leave type, year and source date.");
                Require(!s.Accounts.Any(x => x.Id == account.Id && (x.PersonId != account.PersonId || x.Year != account.Year ||
                    x.LeaveType != account.LeaveType || x.AsOf > account.AsOf)), "Keep the account, year and leave type. Use current evidence.");
                Require(!s.Accounts.Any(x => x.Id != account.Id && x.PersonId == account.PersonId && x.Year == account.Year &&
                    Same(x.LeaveType, account.LeaveType)), "This account already exists. Reconcile it instead.");
                Replace(trial.Accounts, account);
                Require(Bookings.Available(trial, account.PersonId, account.LeaveType, account.Year) >= 0,
                    "The allocation is below existing reservations. Resolve the discrepancy before updating.");
                return trial;
            default:
                throw new RuleException("Unsupported configuration change.");
        }

        foreach (var r in s.Requests.Where(r => Bookings.Pending(r)))
        {
            var owner = trial.Person(r.PersonId);
            Require(trial.People.Any(p => p.Id != owner.Id && p.CanManage(owner.UnitId) && (!r.Exception || !trial.Policy.ManagerExceptions || p.Access=="Manager")),
                "A pending review would lose its independent reviewer.");
        }
        foreach (var unitId in affected.Where(id => trial.Unit(id).Active))
            Verify(trial, unitId, target);
        return trial;
    }

    private static bool FutureWork(State s, string unit, string? person = null)
    {
        bool InScope(string id) => person != null ? person == id : s.Person(id).UnitId == unit;
        return s.Requests.Any(x => InScope(x.PersonId) && x.End >= s.Today && (x.Holds || Bookings.Waiting(x) || Bookings.Pending(x)))
            || s.Duties.Any(x => InScope(x.PersonId) && x.Date >= s.Today && x.Status == "Published")
            || s.Tasks.Any(x => x.UnitId == unit && x.Date >= s.Today && x.Status == "Confirmed" &&
                (person == null || x.People.Contains(person)));
    }

    private static void Verify(State trial, string unit, Entity target)
    {
        Require(trial.People.Any(p => p.UnitId == unit && p.Active && p.WorkDays.Count != 0),
            "Set up employees before opening a unit.");
        var dates = new HashSet<DateOnly>();
        if (target is DayRule specific) dates.Add(specific.Date);
        else
        {
            for (int i = 0; i < Math.Max(7, trial.Policy.WindowDays); i++) dates.Add(trial.Today.AddDays(i));
            dates.UnionWith(trial.Rules.Where(r => r.UnitId == "" || r.UnitId == unit).Select(r => r.Date));
            dates.UnionWith(trial.Roles.Where(r => r.UnitId == unit && r.Date.HasValue).Select(r => r.Date!.Value));
            dates.UnionWith(trial.Duties.Where(d => d.UnitId == unit && d.Status == "Published").Select(d => d.Date));
            dates.UnionWith(trial.Tasks.Where(t => t.UnitId == unit && t.Status == "Confirmed").Select(t => t.Date));
            dates.UnionWith(trial.Requests.Where(r => r.Holds && trial.Person(r.PersonId).UnitId == unit).SelectMany(r => r.Dates));
        }
        foreach (var day in dates.Where(d => d >= trial.Today).Order())
        {
            var problem = Scheduling.Check(trial, day, unit);
            if (problem != null) throw new RuleException($"{trial.Unit(unit).Name} · {problem}");
        }
    }

    private static void Replace<T>(List<T> rows, T value) where T : Entity
    {
        rows.RemoveAll(x => x.Id == value.Id);
        rows.Add(value);
    }

    private static string Name(string value) => value.Trim().Length is > 0 and <= 120 ? value.Trim()
        : throw new RuleException("Use a label between one and 120 characters.");
    public static bool ValidEmail(string email) => email.Length <= 254 &&
        System.Net.Mail.MailAddress.TryCreate(email, out var parsed) && parsed.Address == email && email.Split('@')[^1].Contains('.');
    private static bool Same(string x, string y) => string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
    private static void Limits(params int?[] limits) =>
        Require(limits.All(x => x is null or >= 0 and <= 10000), "Limits must be between zero and 10,000.");
}
