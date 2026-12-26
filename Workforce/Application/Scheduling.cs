using Google.OrTools.Sat;

namespace Workforce;

/// <summary>
/// One feasibility model for time away, task staffing, roster publication and WFH simulations.
/// Solver inputs are an isolated snapshot. Only a successful command changes durable state.
/// </summary>
public static class Scheduling
{
    // Load the native libraries before accepting traffic. A missing or unusable
    // solver must be caught before the first employee tries to reserve a day.
    public static void VerifyRuntime()
    {
        var model = new CpModel();
        var seat = model.NewBoolVar("readiness");
        model.Add(seat == 1);
        using var solver = new CpSolver();
        if (Solve(model, solver, "Solver unavailable.", 5) != null || !solver.BooleanValue(seat))
            throw new InvalidOperationException("The scheduling engine failed its startup check.");
    }

    public static string? Check(State s, DateOnly date, string unitId) =>
        Evaluate(s, date, unitId).Error;

    public static string Time(int minute) => $"{minute / 60:00}:{minute % 60:00}";

    private static bool Overlap(int start, int end, int otherStart, int otherEnd) =>
        start < otherEnd && otherStart < end;

    private static string? Solve(CpModel model, CpSolver solver, string diagnostic, double seconds)
    {
        if (seconds <= 0) return "Incomplete coverage check. Retry before confirming.";
        solver.StringParameters = FormattableString.Invariant(
            $"max_time_in_seconds:{seconds} num_search_workers:1 random_seed:1");
        return solver.Solve(model) switch
        {
            CpSolverStatus.Feasible or CpSolverStatus.Optimal => null,
            CpSolverStatus.Infeasible => diagnostic,
            CpSolverStatus.ModelInvalid => "Incomplete coverage check. Ask an administrator to check the staffing rules.",
            _ => "Incomplete coverage check. Retry before confirming."
        };
    }

    // A seat is an indivisible time interval. Two consecutive seats may share a worker
    // only when the roles are compatible. Fixed task seats use this exact same model.
    private sealed record Seat(DateOnly Day, string Unit, string Role, string? Task,
        int Number, int Start, int End, bool OnSite, string? Locked, string? Previous);
    private sealed record Decision(Seat Seat, string Person, BoolVar Value);
    private sealed class Model
    {
        public CpModel Problem { get; } = new();
        public List<Seat> Seats { get; } = [];
        public List<Decision> Choices { get; } = [];
        public Dictionary<(DateOnly Day, string Person), BoolVar> Home { get; } = [];

        public Dictionary<(DateOnly Day, string Person), int> Used { get; } = [];
        public List<(DateOnly Day, string Person, int Start, int End)> Elapsed { get; } = [];

        // Keep elapsed time separate from effort. Finishing early releases the unused
        // interval but never restores minutes that have already been worked.
        public void RecordWork(State state, WorkItem task)
        {
            int end = task.End;
            if (task.CompletedAt is { } done)
            {
                var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(done, DateTimeKind.Utc),
                    TimeZoneInfo.FindSystemTimeZoneById(state.Policy.Zone));
                if (DateOnly.FromDateTime(local) == task.Date)
                    end = Math.Min(end, (int)Math.Ceiling(local.TimeOfDay.TotalMinutes));
            }
            int count = task.People.Count;
            for (int n = 0; n < count; n++)
            {
                var key = (task.Date, task.People[n]);
                int effort = task.ActualMinutes / count + (n < task.ActualMinutes % count ? 1 : 0);
                Used[key] = Used.GetValueOrDefault(key) + effort;
                if (end > task.Start) Elapsed.Add((task.Date, task.People[n], task.Start, end));
            }
        }

        public void AddSeat(Seat seat, List<string> candidates)
        {
            Seats.Add(seat);
            var options = new List<BoolVar>();
            foreach (string id in candidates)
            {
                var x = Problem.NewBoolVar($"seat{Seats.Count}_{id}");
                Choices.Add(new(seat, id, x));
                options.Add(x);
                if (seat.OnSite && Home.TryGetValue((seat.Day, id), out var remote))
                    Problem.Add(x + remote <= 1);
            }
            Problem.AddExactlyOne(options);
        }
    }

    private static string? Validate(Model model, List<Decision> chosen,
        HashSet<(DateOnly Day, string Person)> remote,
        Func<Seat, Seat, bool> clash, Func<string, int> limit)
    {
        const string bad = "Incomplete assignment verification. Please retry.";
        if (chosen.Count != model.Seats.Count ||
            !model.Seats.ToHashSet().SetEquals(chosen.Select(c => c.Seat))) return bad;
        foreach (var group in chosen.GroupBy(c => (c.Seat.Day, c.Person)))
        {
            var duties = group.Select(c => c.Seat).ToList();
            if (duties.Sum(x => x.End - x.Start) + model.Used.GetValueOrDefault(group.Key) > limit(group.Key.Person)) return bad;
            foreach (var seat in duties)
            {
                if (model.Elapsed.Any(t => t.Day == seat.Day && t.Person == group.Key.Person &&
                    Overlap(t.Start, t.End, seat.Start, seat.End))) return bad;
                if (seat.Locked != null && group.Key.Person != seat.Locked) return bad;
                if (seat.OnSite && remote.Contains(group.Key)) return bad;
                if (duties.Any(other => seat != other && clash(seat, other))) return bad;
            }
        }
        return null;
    }

    private static void EnforceWorkload(Model model, Func<Seat, Seat, bool> clash, Func<string, int> limit)
    {
        foreach (var group in model.Choices.GroupBy(x => (x.Seat.Day, x.Person)))
        {
            var duties = group.ToArray();
            for (var i = 0; i < duties.Length; i++)
                for (var j = 0; j < i; j++)
                    if (clash(duties[i].Seat, duties[j].Seat))
                        model.Problem.Add(duties[i].Value + duties[j].Value <= 1);
            model.Problem.Add(LinearExpr.Sum(duties.Select(x =>
                x.Value * (x.Seat.End - x.Seat.Start))) <= Math.Max(0, limit(group.Key.Person) - model.Used.GetValueOrDefault(group.Key)));
        }
    }

    public sealed record Coverage(string? Error, List<Duty> Duties, List<string> Team, bool Optimal);
    public sealed record Capacity(int Eligible, int Places, int Served, int UpperBound,
        bool Optimal, string? Error, Dictionary<string, int> PerUnit);

    public static IEnumerable<Role> Required(State s, DateOnly date, string unitId) =>
        s.Roles.Where(r => r.UnitId == unitId &&
            (r.Date is { } on ? on == date : r.Days.Contains((int)date.DayOfWeek)));

    public static bool Qualified(Person p, DateOnly date, string skills) =>
        (p.QualifiedUntil is null || date <= p.QualifiedUntil) &&
        (string.IsNullOrWhiteSpace(skills) || skills.Split(',', StringSplitOptions.TrimEntries)
            .All(skill => skill.Length > 0 && p.Skills.Contains(skill, StringComparer.OrdinalIgnoreCase)));

    private static bool Clash(State s, Seat a, Seat b) =>
        Overlap(a.Start, a.End, b.Start, b.End) ||
        (a.Task == null && b.Task == null && s.Roles.Any(r =>
            (r.Id == a.Role && r.Incompatible.Contains(b.Role)) ||
            (r.Id == b.Role && r.Incompatible.Contains(a.Role))));

    private static string? AddDay(State s, Model model, DateOnly day, Unit unit,
        bool simulation, bool baseline, bool unlock, IReadOnlyList<Duty>? pins,
        IReadOnlyList<WorkItem>? extra, int? trialCap)
    {
        string id = unit.Id;
        string when = $"{day:ddd d MMM}";
        var people = s.People.Where(p => p.UnitId == id && p.Active).OrderBy(p => p.Id).ToList();
        var active = people.Where(p => s.Working(p, day)).ToList();
        var records = s.Requests.Where(r => r.Holds && r.Dates.Contains(day) && (!baseline || r.Kind != "WFH")).ToList();
        var away = records.Where(x => x.Kind != "WFH").Select(x => x.PersonId).ToHashSet();
        var home = records.Where(x => x.Kind == "WFH").Select(x => x.PersonId).ToHashSet();
        var published = s.Duties.Where(x => x.Date == day && x.UnitId == id && x.Status == "Published").ToList();
        var plans = s.Tasks.Where(t => t.UnitId == id && t.Date == day && t.Status == "Confirmed")
            .Concat(extra?.Where(t => t.UnitId == id && t.Date == day) ?? []).ToList();

        if (!unit.Active) return "This unit is inactive.";
        if (!s.Open(id, day))
        {
            if (published.Count > 0 || plans.Count > 0 || people.Any(p => home.Contains(p.Id) || away.Contains(p.Id)))
                return $"{when} is closed. Resolve affected commitments before continuing.";
            return null;
        }
        var ids = people.Select(p => p.Id).ToHashSet();
        if (records.Where(r => ids.Contains(r.PersonId)).GroupBy(r => r.PersonId).Any(g => g.Count() > 1))
            return $"Overlapping reservations on {when}.";
        if (people.Except(active).Any(p => home.Contains(p.Id) || away.Contains(p.Id)))
            return $"A reservation on {when} is outside the working calendar.";
        if (active.Any(p => home.Contains(p.Id) && (!p.WfhEligible ||
            s.Requests.Where(r => r.Holds && r.PersonId == p.Id && r.Kind == "WFH")
            .SelectMany(r => r.Dates).Count(d => State.Monday(d) == State.Monday(day)) > 1)))
            return $"A WFH reservation on {when} conflicts with weekly eligibility.";

        var rule = s.Rule(id, day);
        var available = active.Where(p => !away.Contains(p.Id)).ToList();
        int minOffice = rule?.MinOffice ?? unit.MinOffice;
        int minStaff = rule?.MinStaff ?? unit.MinStaff;
        int maxAway = rule?.MaxAway ?? unit.MaxAway;
        int cap = rule?.WfhCap ?? trialCap ?? unit.WfhCap;
        if (active.Count - available.Count > maxAway)
            return $"Absence limit reached on {when}. Try another date.";
        if (available.Count < minStaff)
            return $"{when} needs {minStaff} working staff. Find additional cover or try another date.";
        if (available.Count(p => !home.Contains(p.Id)) < minOffice)
            return $"{when} needs {minOffice} on site. Find additional office cover or try another date.";
        if (available.Count(p => home.Contains(p.Id)) > cap || home.Count > s.Policy.DailyCap)
            return $"WFH limit reached on {when}. Try another date.";
        if (simulation)
        {
            foreach (var p in available.Where(p => p.WfhEligible))
            {
                var remote = model.Problem.NewBoolVar($"wfh{day.DayNumber}_{p.Id}");
                model.Home.Add((day, p.Id), remote);
                if (home.Contains(p.Id)) model.Problem.Add(remote == 1);
                else if (!baseline && (day < s.Today || day == s.Today && s.Now.TimeOfDay.TotalMinutes >= p.Start))
                    model.Problem.Add(remote == 0); // Closed shifts are not remaining opportunities.
            }
            model.Problem.Add(LinearExpr.Sum(available.Where(p => p.WfhEligible)
                .Select(p => model.Home[(day, p.Id)])) <= Math.Min(cap, available.Count - minOffice));
        }

        foreach (var done in s.Tasks.Where(t => t.UnitId == id && t.Date == day && t.Status is "Completed" or "Interrupted"))
            model.RecordWork(s, done);

        var roles = Required(s, day, id).ToList();
        var rows = (pins ?? []).Where(x => x.UnitId == id && x.Date == day).ToList();
        if (!unlock && published.Count > 0 && (published.Count != roles.Sum(r => r.Count) ||
            published.Any(x => !roles.Any(r => r.Id == x.RoleId && x.Seat >= 1 && x.Seat <= r.Count))))
            return $"Published roles on {when} no longer match demand. Prepare a replacement roster.";

        string? Add(Seat seat, string skill, string label)
        {
            if (seat.Start < 0 || seat.Start >= seat.End || seat.End > 1440)
                return $"Invalid time range for {label} on {when}.";
            var eligible = available.Where(p =>
                (seat.Locked == null || p.Id == seat.Locked) &&
                (!seat.OnSite || !home.Contains(p.Id)) &&
                p.Start <= seat.Start && p.End >= seat.End && p.MaxMinutes >= seat.End - seat.Start &&
                !model.Elapsed.Any(t => t.Day == seat.Day && t.Person == p.Id &&
                    Overlap(t.Start, t.End, seat.Start, seat.End)) &&
                Qualified(p, day, skill)).Select(p => p.Id).ToList();
            if (eligible.Count == 0)
                return $"{when} · {Time(seat.Start)}–{Time(seat.End)}. No eligible {(seat.OnSite ? "on-site " : "")}cover for {label}. Check qualifications and fixed assignments.";
            model.AddSeat(seat, eligible);
            return null;
        }

        foreach (var role in roles)
        {
            if (string.IsNullOrWhiteSpace(role.Skill))
                return $"Missing qualification requirements for {role.Name} on {when}.";
            if (role.Count < 0 || role.Count > available.Count)
                return $"{when} needs {role.Count} distinct people for {role.Name}. Arrange qualified relief.";
            for (int i = 1; i <= role.Count; i++)
            {
                var previous = published.Where(x => x.RoleId == role.Id && x.Seat == i).ToList();
                var fixedRows = rows.Where(x => x.RoleId == role.Id && x.Seat == i).ToList();
                if (fixedRows.Count > 1 || previous.Count > 1)
                    return $"Duplicate seat for {role.Name} on {when}. Resolve the roster conflict.";
                var prior = previous.FirstOrDefault()?.PersonId;
                var locked = unlock ? fixedRows.FirstOrDefault()?.PersonId : prior;
                if (unlock && day == s.Today && role.End <= s.Now.TimeOfDay.TotalMinutes)
                {
                    if (prior == null || locked != null && locked != prior)
                        return $"The {role.Name} shift has ended. Historical seats cannot be assigned retroactively.";
                    locked = prior;
                }
                var issue = Add(new(day, id, role.Id, null, i, role.Start, role.End, role.OnSite, locked, prior),
                    role.Skill, role.Name);
                if (issue != null) return issue;
            }
        }
        foreach (var task in plans)
        {
            bool fixedTeam = task.Status == "Confirmed";
            if (task.Count < 1 || task.Count > available.Count || task.End > task.Deadline ||
                fixedTeam && (task.People.Count != task.Count || task.People.Distinct().Count() != task.Count))
                return $"Check task timing and required headcount on {when}.";
            for (int n = 0; n < task.Count; n++)
            {
                var issue = Add(new(day, id, "", task.Id, n + 1, task.Start, task.End, task.OnSite,
                    fixedTeam ? task.People[n] : null, null), task.Skill, "a required task");
                if (issue != null) return issue;
            }
        }
        // Scheduled shifts define the operating span, including the shifts of staff
        // who are now absent. Check gaps and staggered handovers even without a role seat.
        var bounds = active.SelectMany(p => new[] { p.Start, p.End }).Distinct().Order().ToArray();
        foreach (int at in bounds.SkipLast(1))
        {
            var present = available.Where(p => p.Start <= at && at < p.End).ToList();
            if (present.Count < minStaff || present.Count(p => !home.Contains(p.Id)) < minOffice)
                return $"Staffing falls below minimum on {when} at {Time(at)}. Check shift times and on-site cover.";
            if (simulation)
                model.Problem.Add(LinearExpr.Sum(present.Where(p => p.WfhEligible)
                    .Select(p => model.Home[(day, p.Id)])) <= present.Count - minOffice);
        }
        return null;
    }

    // Keep agreed seats first. Then balance the peak fraction of available time used
    // and prefer workers with fewer recent comparable duties. No penalty relaxes a rule.
    private static void Balance(State s, Model model, DateOnly first, bool task)
    {
        var history = first.AddDays(-7 * Math.Clamp(s.Policy.RotationWeeks, 1, 104));
        var prior = s.Duties.Where(d => d.Status == "Published" && d.Date >= history && d.Date < first).ToList();
        var workloads = s.Tasks.Where(t => t.Status is "Completed" or "Confirmed" or "Interrupted" &&
            t.Date >= history && t.Date < first).ToList();
        var peak = model.Problem.NewIntVar(0, 1000, "peak_workload");
        var costs = new List<LinearExpr>();
        var changed = new List<BoolVar>();
        foreach (var group in model.Choices.GroupBy(c => c.Person))
        {
            var p = s.Person(group.Key);
            int days = group.Select(x => x.Seat.Day).Distinct().Count();
            int capacity = Math.Max(1, days * Math.Min(p.MaxMinutes, p.End - p.Start));
            int used = group.Select(x => x.Seat.Day).Distinct().Sum(day => model.Used.GetValueOrDefault((day, p.Id)));
            model.Problem.Add(1000 * (LinearExpr.Sum(group.Select(c => c.Value * (c.Seat.End - c.Seat.Start))) + Math.Min(used, capacity)) <= peak * capacity);
            int recentTasks = workloads.Count(t => t.People.Contains(p.Id));
            foreach (var c in group)
            {
                if (c.Seat.Previous is { } old && c.Person != old) changed.Add(c.Value);
                int recent = c.Seat.Task != null ? recentTasks :
                    prior.Count(d => d.PersonId == p.Id && d.RoleId == c.Seat.Role);
                if (!task || c.Seat.Task != null)
                    costs.Add(c.Value * Math.Min(365, recent));
            }
            foreach (var role in group.Where(c => c.Seat.Task == null).GroupBy(c => c.Seat.Role))
            {
                foreach (var entry in role.GroupBy(c => c.Seat.Day))
                {
                    var preceding = role.Where(x => x.Seat.Day == entry.Key.AddDays(-1)).ToList();
                    var today = LinearExpr.Sum(entry.Select(d => d.Value));
                    if (preceding.Count > 0)
                    {
                        var repeated = model.Problem.NewBoolVar("repeat");
                        model.Problem.Add(repeated >= today + LinearExpr.Sum(preceding.Select(d => d.Value)) - 1);
                        costs.Add(2 * repeated);
                    }
                    else if (prior.Any(d => d.RoleId == role.Key && d.PersonId == p.Id && d.Date == entry.Key.AddDays(-1)))
                        costs.Add(2 * today);
                }
            }
        }
        long weight = 1L + 370L * model.Seats.Count;
        var rotation = LinearExpr.Sum(costs);
        var balance = s.Policy.PreferRotation ? rotation * 1001 + peak : peak * weight + rotation;
        model.Problem.Minimize(LinearExpr.Sum(changed) * (1001 * weight) + balance);
    }

    public static Coverage Evaluate(State s, DateOnly date, string unitId,
        int days = 1, bool revise = false, IReadOnlyList<Duty>? pins = null,
        IReadOnlyList<WorkItem>? additional = null, double seconds = 2)
    {
        static Coverage Failure(string why) => new(why, [], [], false);
        if (days is < 1 or > 7) return Failure("Select a day or up to seven days.");
        var m = new Model();
        var unit = s.Unit(unitId);
        for (int i = 0; i < days; i++)
        {
            var error = AddDay(s, m, date.AddDays(i), unit, false, false, revise, pins, additional, null);
            if (error != null) return Failure(error);
        }
        if (revise && pins != null && pins.Any(p => !m.Seats.Any(x =>
            x.Day == p.Date && x.Unit == p.UnitId && x.Role == p.RoleId && x.Number == p.Seat)))
            return Failure("Demand has changed. Generate a fresh draft before publication.");
        EnforceWorkload(m, (a,b) => Clash(s,a,b), id => s.Person(id).MaxMinutes);
        if (revise || additional is {Count: > 0}) Balance(s, m, date, additional is { Count: > 0 });
        using var solver = new CpSolver();
        var roles = m.Seats.Where(x => x.Task == null).Select(x => x.Role).Distinct();
        var names = string.Join(", ", s.Roles.Where(x => roles.Contains(x.Id)).Select(x => x.Name));
        var diagnostic = names.Length > 0
            ? $"Distinct qualified cover unavailable for {names}. Check simultaneous duties, on-site requirements and workload, or try another date."
            : "Task timing, skills or workload conflict. Move a task or arrange additional cover.";
        var issue = Solve(m.Problem, solver, diagnostic, seconds);
        if (issue != null) return Failure(issue);
        var chosen = m.Choices.Where(c => solver.BooleanValue(c.Value)).ToList();
        var remote = chosen.Where(c => s.Status(s.Person(c.Person), c.Seat.Day) == "WFH")
            .Select(c => (c.Seat.Day, c.Person)).ToHashSet();
        var invalid = Validate(m, chosen, remote, (a,b) => Clash(s,a,b), id => s.Person(id).MaxMinutes);
        if (invalid != null) return Failure(invalid);
        var result = chosen.Where(c => c.Seat.Task == null).Select(c => new Duty
        {
            UnitId = unitId, Date = c.Seat.Day, RoleId = c.Seat.Role, Seat = c.Seat.Number, PersonId = c.Person,
            Pinned = c.Seat.Locked != null && revise, CreatedBy = s.Me.Id
        }).ToList();
        var teams = chosen.Where(c => c.Seat.Task != null && additional?.Any(t => t.Id == c.Seat.Task) == true)
            .Select(c => c.Person).ToList();
        return new(null, result, teams, solver.Response?.Status == CpSolverStatus.Optimal);
    }

    /// <summary>Maximize distinct employees served jointly across all workdays and units.
    /// The baseline keeps confirmed tasks and published duties, lifting only WFH bookings.</summary>
    public static Capacity Week(State s, DateOnly date, bool baseline = false,
        string? trialUnit = null, int? trialCap = null, double seconds = 3)
    {
        var monday = State.Monday(date);
        var units = s.Units.Where(x => x.Active).ToList();
        var model = new Model();
        int eligible = s.People.Count(p => p.Active && p.WfhEligible && units.Any(u => u.Id == p.UnitId));
        int places = 0;
        Capacity Failed(string reason) => new(eligible, places, 0, eligible, false, reason, []);
        string? blocked = null;
        for (int i = 0; i < 7; i++)
        {
            var day = monday.AddDays(i);
            int caps = 0;
            foreach (var unit in units)
            {
                var trial = trialUnit == unit.Id ? trialCap : null;
                if (s.Open(unit.Id, day)) caps += s.Rule(unit.Id, day)?.WfhCap ?? trial ?? unit.WfhCap;
                blocked ??= AddDay(s, model, day, unit, true, baseline, false, null, null, trial);
            }
            places += Math.Min(s.Policy.DailyCap, caps);
            model.Problem.Add(LinearExpr.Sum(model.Home.Where(x => x.Key.Day == day)
                .Select(x => x.Value)) <= s.Policy.DailyCap);
        }
        if (blocked != null) return Failed(blocked);
        foreach (var group in model.Home.GroupBy(x => x.Key.Person))
            model.Problem.AddAtMostOne(group.Select(x => x.Value));
        EnforceWorkload(model, (a,b) => Clash(s,a,b), id => s.Person(id).MaxMinutes);
        model.Problem.Maximize(LinearExpr.Sum(model.Home.Values));
        using var solver = new CpSolver();
        var error = Solve(model.Problem, solver,
            "Existing duties cannot be covered. Inspect daily warnings before allocating WFH.", seconds);
        if (error != null) return Failed(error);
        var served = model.Home.Where(x => solver.BooleanValue(x.Value)).Select(x => x.Key).ToHashSet();
        var invalid = Validate(model, model.Choices.Where(c => solver.BooleanValue(c.Value)).ToList(), served,
            (a,b) => Clash(s,a,b), id => s.Person(id).MaxMinutes);
        if (invalid != null || served.Select(x => x.Person).Distinct().Count() != served.Count)
            return Failed("Incomplete verification of weekly capacity.");
        var byUnit = units.ToDictionary(u => u.Id, u => served.Count(x => s.Person(x.Person).UnitId == u.Id));
        return new(eligible, places, served.Count, (int)Math.Round(solver.BestObjectiveBound),
            solver.Response?.Status == CpSolverStatus.Optimal, null, byUnit);
    }

    private static void Manage(State s, string unit)
    {
        if (!s.Me.CanManage(unit) || !s.Unit(unit).Active) throw new RuleException("Unit supervisor access required.");
    }

    public static Coverage Draft(State s, string unit, DateOnly start, int days,
        string? editId = null, string? replacement = null, bool clearPins = false)
    {
        Manage(s, unit);
        if (start < s.Today || days is < 1 or > 7) throw new RuleException("Choose up to seven days from today onwards.");
        var draft = s.Duties.Where(d => d.Status == "Draft" && d.UnitId == unit && d.Date >= start &&
            d.Date < start.AddDays(days)).ToList();
        var pins = draft.Where(d => d.Pinned && !clearPins && d.Id != editId).ToList();
        if (editId != null)
        {
            var d = draft.SingleOrDefault(x => x.Id == editId) ?? throw new RuleException("This draft has changed.");
            if (!string.IsNullOrWhiteSpace(replacement))
                pins.Add(new() { UnitId = unit, Date = d.Date, RoleId = d.RoleId, Seat = d.Seat, PersonId = replacement });
        }
        var result = Evaluate(s, start, unit, days, revise: true, pins: pins);
        if (result.Error != null) throw new RuleException(result.Error);
        if (result.Duties.Count == 0) throw new RuleException("No required roles in this period. Select another day or configure demand.");
        int version = 1 + s.Duties.Where(d => d.UnitId == unit).Select(x => x.Version).DefaultIfEmpty().Max();
        foreach (var old in draft) old.Status = "Replaced";
        foreach (var duty in result.Duties) { duty.Version = version; s.Duties.Add(duty); }
        s.Audit("Roster drafted", $"{unit} · v{version} · {start:yyyy-MM-dd} · {result.Duties.Count} seats · " +
            (result.Optimal ? "Optimal" : "Feasible"));
        if (s.Policy.PublicationReview)
            foreach (var p in s.People.Where(p => p.Active && p.Access == "Manager" && p.Id != s.Me.Id))
                s.Notify(p.Id, $"Review {s.Unit(unit).Name} roster v{version} from {start:d MMM}.");
        return result;
    }

    public static void Publish(State s, string unit, DateOnly start, int days, bool approve = false)
    {
        Manage(s, unit);
        if (start < s.Today || days is < 1 or > 7) throw new RuleException("Only current and future dates can be published.");
        var rows = s.Duties.Where(d => d.UnitId == unit && d.Date >= start && d.Date < start.AddDays(days)).ToList();
        var draft = rows.Where(d => d.Status == "Draft").ToList();
        if (draft.Count == 0) throw new RuleException("Generate a draft first.");
        if (s.Policy.PublicationReview && (!approve || s.Me.Access != "Manager" || draft.Any(x => x.CreatedBy == s.Me.Id)))
            throw new RuleException("A different department manager must review and publish this version.");
        var result = Evaluate(s, start, unit, days, revise: true, pins: draft);
        if (result.Error != null) throw new RuleException(result.Error);
        if (result.Duties.Count != draft.Count) throw new RuleException("Role requirements changed. Generate a complete draft.");
        var published = rows.Where(d => d.Status == "Published").ToList();
        var changed = Changes(draft, published).Concat(Changes(published, draft)).Distinct().ToList();
        foreach (var old in published) old.Status = "Superseded";
        foreach (var d in draft)
        {
            d.Status = "Published";
            d.ReviewedBy = s.Me.Id;
        }
        foreach (var id in changed)
            s.Notify(id, $"Your roster changed for {start:d MMM}–{start.AddDays(days - 1):d MMM}. Check your assignments.");
        s.Audit("Roster published", $"{unit} · {start:yyyy-MM-dd} · v{string.Join(", ", draft.Select(x => x.Version).Distinct())} · " +
            $"{draft.Count} seats · {changed.Count} affected employees");
    }

    private static IEnumerable<string> Changes(List<Duty> from, List<Duty> to) =>
        from.Where(x => !to.Any(y => y.Date == x.Date && y.RoleId == x.RoleId && y.PersonId == x.PersonId))
            .Select(x => x.PersonId);

    public static void Reject(State s, string unit, DateOnly start, int days, string reason)
    {
        Manage(s, unit);
        var draft = s.Duties.Where(d => d.Status == "Draft" && d.UnitId == unit && d.Date >= start &&
            d.Date < start.AddDays(Math.Clamp(days, 1, 7))).ToList();
        if (s.Me.Access != "Manager" || draft.Count == 0 || draft.Any(x => x.CreatedBy == s.Me.Id))
            throw new RuleException("A different manager must review this draft.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 300) throw new RuleException("Enter a review reason of up to 300 characters.");
        foreach (var row in draft) row.Status = "Returned";
        foreach (var actor in draft.Select(d => d.CreatedBy).Distinct())
            s.Notify(actor, $"Roster from {start:d MMM} returned for amendment. {reason.Trim()}");
        s.Audit("Roster returned", $"{unit} · {start:yyyy-MM-dd} · {reason.Trim()}");
    }

    private static WorkItem FindTask(State s, string id)
    {
        var t = s.Tasks.SingleOrDefault(t => t.Id == id) ?? throw new RuleException("Task not found.");
        Manage(s, t.UnitId);
        return t;
    }

    public static WorkItem SaveTask(State s, WorkItem input, string? editing = null)
    {
        Manage(s, input.UnitId);
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 100 || input.Skill.Length > 200)
            throw new RuleException("Enter a task name up to 100 characters and skills up to 200 characters.");
        if (input.Date < s.Today || !s.Open(input.UnitId, input.Date) || input.Count is < 1 or > 1000 ||
            input.Priority is < 1 or > 3 || input.Start < 0 || input.Start >= input.End ||
            input.End > input.Deadline || input.Deadline > 1440)
            throw new RuleException("Check the operating date, headcount, start, finish and same-day deadline.");
        var task = editing == null ? new WorkItem() : FindTask(s, editing);
        if (task.Status != "Draft" || editing != null && task.UnitId != input.UnitId)
            throw new RuleException("Only a draft in this unit can be edited.");
        if (input.DependencyId.Length > 0)
        {
            var seen = new HashSet<string> { task.Id };
            for (string id = input.DependencyId; id != "";)
            {
                var prerequisite = FindTask(s, id);
                if (prerequisite.UnitId != input.UnitId || !seen.Add(id) || prerequisite.Date > input.Date ||
                    prerequisite.Date == input.Date && prerequisite.End > input.Start)
                    throw new RuleException("Choose a distinct prerequisite finishing before this task.");
                id = prerequisite.DependencyId;
            }
        }
        task.Date = input.Date;
        task.UnitId = input.UnitId;
        task.Name = input.Name.Trim();
        task.Count = input.Count;
        task.Skill = input.Skill.Trim();
        task.Start = input.Start;
        task.End = input.End;
        task.Deadline = input.Deadline;
        task.OnSite = input.OnSite;
        task.Priority = input.Priority;
        task.DependencyId = input.DependencyId;
        if (editing == null) s.Tasks.Add(task);
        s.Audit(editing == null ? "Task drafted" : "Task amended", $"{task.Id} · {task.Date:yyyy-MM-dd} · {task.Count} required");
        return task;
    }

    public static Coverage Recommend(State s, WorkItem item)
    {
        if (Elapsed(s, item))
            return new("The proposed start has passed. Select a future interval.", [], [], false);
        if (item.DependencyId.Length > 0 && !s.Tasks.Any(t => t.Id == item.DependencyId &&
            t.UnitId == item.UnitId && t.Status == "Completed"))
            return new("Complete the prerequisite first.", [], [], false);
        return Evaluate(s, item.Date, item.UnitId, additional: [item]);
    }

    public static void ConfirmTask(State s, string id, IEnumerable<string> expected)
    {
        var task = FindTask(s, id);
        if (task.Status != "Draft" || task.Date < s.Today) throw new RuleException("Choose a current or future draft.");
        var result = Recommend(s, task);
        if (result.Error != null) throw new RuleException(result.Error);
        if (result.Team.Count != task.Count || !expected.Order().SequenceEqual(result.Team.Order()))
            throw new RuleException("The recommended team has changed. Check the new names and confirm again.");
        task.People = result.Team;
        task.Status = "Confirmed";
        foreach (var person in result.Team)
            s.Notify(person, $"Task assigned · {task.Name} · {task.Date:d MMM} at {Time(task.Start)}.");
        s.Audit("Task confirmed", $"{id} · {string.Join(", ", result.Team)}");
    }

    private static bool Elapsed(State s, WorkItem item) =>
        item.Date < s.Today || item.Date == s.Today && item.Start < (int)s.Now.TimeOfDay.TotalMinutes;

    public static void ReturnTask(State s, string id, string reason)
    {
        var task = FindTask(s, id);
        if (task.Status != "Confirmed" || task.Date < s.Today)
            throw new RuleException("Only confirmed current or future work can be returned to draft.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 300)
            throw new RuleException("Give a reason up to 300 characters for releasing these assignments.");
        if (task.Date == s.Today && task.End <= s.Now.TimeOfDay.TotalMinutes)
            throw new RuleException("This interval has ended. Record the effort instead of removing worked time.");
        var former = task.People.ToArray();
        if (task.Date == s.Today && task.Start < s.Now.TimeOfDay.TotalMinutes)
        {
            // Keep the elapsed assignment as history. Releasing the rest of the task
            // cannot restore spent time or make its assignees free retroactively.
            int until = (int)Math.Ceiling(s.Now.TimeOfDay.TotalMinutes);
            s.Tasks.Add(new WorkItem
            {
                UnitId = task.UnitId, Date = task.Date, Name = task.Name, Skill = task.Skill, Count = task.Count,
                Start = task.Start, End = until, Deadline = task.Deadline, OnSite = task.OnSite,
                Priority = task.Priority, Status = "Interrupted", People = [..former],
                ActualMinutes = (until - task.Start) * former.Length
            });
        }
        task.Status = "Draft";
        task.People = [];
        foreach (var person in former)
            s.Notify(person, $"Assignment released · {task.Name} · {task.Date:d MMM}. Check your updated schedule.");
        s.Audit("Task returned to draft", $"{id} · {task.Date:yyyy-MM-dd} · {string.Join(", ", former)} · {reason.Trim()}");
    }

    public static void CompleteTask(State s, string id, int minutes)
    {
        var task = FindTask(s, id);
        if (task.Status != "Confirmed" || minutes is <= 0 or > 1440000)
            throw new RuleException("Choose confirmed work and enter actual person-minutes.");
        if (task.Date > s.Today || task.Date == s.Today && task.Start > s.Now.TimeOfDay.TotalMinutes)
            throw new RuleException("This task has not started yet.");
        task.CompletedAt = s.UtcNow;
        task.ActualMinutes = minutes;
        task.Status = "Completed";
        foreach (var person in task.People) s.Notify(person, $"Task complete · {task.Name}.");
        if (Check(s, task.Date, task.UnitId) is { } issue)
            foreach (var person in s.People.Where(p => p.CanManage(task.UnitId)))
                s.Notify(person.Id, $"Review coverage after recorded task effort. {issue}");
        s.Audit("Task completed", $"{id} · {minutes} person-minutes");
    }

    public sealed record Pressure(DateOnly Day, string Unit, int Office, int Remote, int Away,
        int Required, int ConfirmedMinutes, int DraftMinutes, int AtRiskMinutes, string? Warning);

    public static List<Pressure> Forecast(State s, DateOnly start, int days, string? unitId = null)
    {
        var rows = new List<Pressure>();
        foreach (var unit in s.Units.Where(u => u.Active && s.Me.CanManage(u.Id) && (unitId == null || u.Id == unitId)))
        {
            for (int i = 0; i < Math.Clamp(days, 1, 31); i++)
            {
                var day = start.AddDays(i);
                var tasks = s.Tasks.Where(t => t.UnitId == unit.Id && t.Date == day && t.Status is "Draft" or "Confirmed").ToList();
                if (!s.Open(unit.Id, day) && tasks.Count == 0 &&
                    !s.Duties.Any(d => d.UnitId == unit.Id && d.Date == day && d.Status == "Published")) continue;
                var status = s.People.Where(p => p.UnitId == unit.Id && s.Working(p, day))
                    .Select(p => s.Status(p, day)).ToList();
                var warning = Check(s, day, unit.Id);
                int risk = 0;
                static int Effort(WorkItem t) => (t.End - t.Start) * t.Count;
                var scenario = new List<WorkItem>();
                foreach (var task in tasks.Where(t => t.Status == "Draft").OrderBy(t => t.Priority).ThenBy(t => t.Deadline))
                {
                    scenario.Add(task);
                    string? conflict = Elapsed(s, task) ? "The start has passed. Select a later interval." :
                        task.DependencyId != "" && !s.Tasks.Any(t => t.Id == task.DependencyId && t.Status == "Completed")
                        ? "Prerequisite work remains open."
                        : Evaluate(s, day, unit.Id, additional: scenario).Error;
                    if (conflict == null) continue;
                    scenario.Remove(task);
                    risk += Effort(task);
                    warning ??= $"Draft at risk · {task.Name}. {conflict}";
                }
                rows.Add(new(day, unit.Id, status.Count(x => x == "Office"), status.Count(x => x == "WFH"),
                    status.Count(x => x == "Away"), Required(s, day, unit.Id).Sum(r => r.Count),
                    tasks.Where(t => t.Status == "Confirmed").Sum(Effort),
                    tasks.Where(t => t.Status == "Draft").Sum(Effort), risk, warning));
            }
        }
        return rows.OrderBy(r => r.Day).ThenBy(r => r.Unit).ToList();
    }
}
