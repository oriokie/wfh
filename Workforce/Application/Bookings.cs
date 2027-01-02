namespace Workforce;

public sealed record PlanInput(
    bool Wfh,
    DateOnly Start,
    DateOnly End,
    string LeaveType = "",
    string? ReplacesId = null,
    bool Exception = false,
    string Reason = "",
    string Portion = "Full",
    bool RequireReview = false);

/// <summary>A preview is advisory. Save, promotion and review each repeat the checks on a fresh snapshot.</summary>
public sealed record BookingCheck(
    bool Allowed,
    string Message,
    bool CanWait = false,
    bool Incomplete = false,
    DateOnly? BlockedDay = null);

public static class Bookings
{
    public static bool Competitive(DateOnly date) => date.DayOfWeek is DayOfWeek.Monday or DayOfWeek.Friday;
    private static DateOnly Monday(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    private static IEnumerable<DateOnly> Range(DateOnly start, DateOnly end)
    {
        for (var day = start.DayNumber; day <= end.DayNumber; day++)
            yield return DateOnly.FromDayNumber(day);
    }

    private static Person Actor(State s)
    {
        var person = s.Person(s.Me.Id);
        if (!person.Active) throw new RuleException("This account is inactive.");
        return person;
    }

    public static DateTime Open(State s, DateOnly date) =>
        date.ToDateTime(new TimeOnly(9, 0)).AddDays(-s.Policy.WindowDays);

    public static DateTime Release(State s, DateOnly date)
    {
        var day = date;
        var opening = Open(s, date);
        for (var left = s.Policy.ReleaseDays; left > 0;)
        {
            day = day.AddDays(-1);
            if (day < DateOnly.FromDateTime(opening)) return opening;
            if (s.Open("", day)) left--;
        }
        var release = day.ToDateTime(new TimeOnly(12, 0));
        return release < opening ? opening : release;
    }

    public static int Score(State s, string personId, DateOnly date) =>
        Rank(s, personId, date, s.Policy.HistoryWeeks);

    private static int Rank(State s, string personId, DateOnly date, int historyWeeks,
        DateTime? cutoff = null, string except = "")
    {
        var monday = Monday(date);
        var first = monday.AddDays(-7 * historyWeeks);
        var days = s.Requests.Where(x => x.PersonId == personId && x.Kind == "WFH"
            && x.Id != except && Competitive(x.Start)
            && (cutoff is null ? x.Holds :
                (x.AllocatedAt ?? (x.Holds ? x.SubmittedAt : DateTime.MaxValue)) < cutoff
                && (x.ClosedAt == null || x.ClosedAt >= cutoff)))
            .Select(x => x.Start).Distinct().ToList();
        var score = days.Count(day => first <= day && day < monday);
        // Reserving a later competitive date first must not unlock a second priority place.
        return days.Any(day => Monday(day) > monday) ? Math.Max(1, score) : score;
    }

    public static decimal Available(State s, string personId, string leaveType, int year) =>
        Balance(s, personId, leaveType, year, "", "") ?? 0;

    private static decimal? Balance(State s, string personId, string type, int year,
        string except, string replacing)
    {
        var account = s.Accounts.SingleOrDefault(a => a.PersonId == personId &&
            a.LeaveType == type && a.Year == year);
        if (account == null) return null;
        if (account.Uncapped) return 100000;
        return account.Days - s.Requests.Where(r => r.PersonId == personId && r.Kind == "Leave"
            && r.Holds && !r.Emergency && r.LeaveType == type && r.Id != except && r.Id != replacing)
            .Sum(r => r.DaysIn(year));
    }

    public static bool Waiting(Request r) => r.Status is "Waitlisted" or "Checking";
    public static bool Pending(Request r) => r.Status is "Pending review" or "Change requested";
    public static bool Editable(State s, Request r) => r.PersonId == s.Me.Id && !r.Emergency
        && r.Status is "Planned" or "Confirmed"
        && !Started(s, r, s.Me)
        && !s.Requests.Any(t => t.ReplacesId == r.Id && (Waiting(t) || Pending(t)));

    private static bool EligibleReviewer(State s, Request item, Person reviewer) =>
        reviewer.Id != item.PersonId && reviewer.CanManage(s.Person(item.PersonId).UnitId) &&
        (!item.Exception || !s.Policy.ManagerExceptions || reviewer.Access == "Manager");

    public static bool CanReview(State s, Request r) => Pending(r) && EligibleReviewer(s, r, s.Me);

    public static bool NeedsReconciliation(State s, Request r)
    {
        if (r.Status != "Pending review") return false;
        var owner = s.Person(r.PersonId);
        return r.Exception ? s.Now >= r.Start.ToDateTime(TimeOnly.MinValue).AddMinutes(owner.End)
            : Started(s, r, owner);
    }

    public static bool CanCancel(State s, Request r) => r.PersonId == s.Me.Id && !r.Emergency
        && (Waiting(r) || r.Status == "Change requested" || r.Holds && !Started(s, r, s.Me));

    private static bool Started(State s, Request r, Person p) =>
        r.Dates.Count != 0 && s.Now >= r.Dates.Min().ToDateTime(TimeOnly.MinValue).AddMinutes(p.Start);

    private static Request Build(State s, PlanInput input)
    {
        var p = Actor(s);
        var r = new Request
        {
            PersonId = p.Id, Kind = input.Wfh ? "WFH" : "Leave",
            Start = input.Start, End = input.End, LeaveType = input.Wfh ? "" : input.LeaveType,
            Portion = input.Wfh ? "Full" : LeaveCodes.NormalizePortion(input.Portion),
            ReplacesId = input.ReplacesId ?? "", Exception = input.Exception, Reason = input.Reason.Trim(),
            SubmittedAt = s.Now, PolicyVersion = s.Policy.Version, HistoryWeeks = s.Policy.HistoryWeeks,
            ReviewRequired = input.RequireReview || input.Exception || !input.Wfh && s.Policy.LeaveReview
        };
        if (input.Start < s.Today || input.End < input.Start || input.Wfh && input.Start != input.End)
            return r;
        if (!input.Wfh && input.End.Year - input.Start.Year > s.Accounts.Count(a => a.PersonId == p.Id) + 1)
            return r;
        r.Dates = Range(input.Start, input.End).Where(d => input.Wfh ? s.Working(p, d) : s.LeaveDay(p, d)).ToList();
        if (input.Wfh && Competitive(input.Start))
        {
            r.ReleaseAt = Release(s, input.Start);
            r.PriorityScore = Rank(s, p.Id, input.Start, r.HistoryWeeks, except: r.ReplacesId);
        }
        return r;
    }

    public static BookingCheck Preview(State s, PlanInput input) => Check(s, Build(s, input));
    public static IReadOnlyList<DateOnly> Workdays(State s, PlanInput input) => Build(s, input).Dates;

    private static BookingCheck Check(State s, Request r, bool review = false)
    {
        var p = s.Person(r.PersonId);
        if (!p.Active || !s.Unit(p.UnitId).Active) return new(false, "This person or unit is inactive.");
        if (r.End < r.Start) return new(false, "The end must be on or after the start.");
        // A saved range can begin with a weekend or closure. Its first workday is the deadline.
        if (r.Start < s.Today && (r.Dates.Count == 0 || r.Dates[0] < s.Today))
            return new(false, "Past dates are closed for planning.");
        if (r.Kind == "WFH" && r.End != r.Start) return new(false, "Choose one WFH day.");
        if (r.Kind == "Leave" && r.HalfDay && (r.Start != r.End || r.Dates.Count != 1))
            return new(false, "A morning or afternoon half-day must be a single working day.");
        if (r.Dates.Count == 0) return new(false, "Select a scheduled working day with an available account.");
        if (!r.Dates.SequenceEqual(Range(r.Start, r.End).Where(d => r.Kind == "WFH" ? s.Working(p, d) : s.LeaveDay(p, d))))
            return new(false, "The working calendar changed. Check the dates and submit a new plan.");
        if (r.Exception)
        {
            if (r.Kind != "WFH" || r.Start != s.Today || !Started(s, r, p)
                || s.Now.TimeOfDay.TotalMinutes >= p.End)
                return new(false, "A late WFH exception is only for today's shift while it is in progress.");
            if (r.Reason.Length is < 1 or > 350)
                return new(false, "Give a brief operational reason, up to 350 characters.");
        }
        else if (Started(s, r, p)) return new(false, "This shift has started. Contact the duty supervisor.");

        Request? old = null;
        if (r.ReplacesId != "")
        {
            old = s.Requests.SingleOrDefault(x => x.Id == r.ReplacesId);
            if (old == null || old.PersonId != p.Id || old.Kind != r.Kind || old.Emergency
                || old.Status is not ("Planned" or "Confirmed") || Started(s, old, p))
                return new(false, "The original booking is no longer available to change.");
            if (old.Start == r.Start && old.End == r.End && old.LeaveType == r.LeaveType && old.Portion == r.Portion)
                return new(false, "Change the dates or leave type before saving.");
            if (s.Requests.Any(t => t.Id != r.Id && t.ReplacesId == old.Id && (Waiting(t) || Pending(t))))
                return new(false, "Withdraw the earlier change before requesting another.");
        }

        var others = s.Requests.Where(t => t.PersonId == p.Id && t.Id != r.Id &&
            t.Id != r.ReplacesId).ToList();
        if (others.Any(t => t.Holds && t.Dates.Intersect(r.Dates).Any()))
            return new(false, "These dates overlap an existing reservation.");
        if (!review && others.Any(t => Waiting(t) && t.Kind == r.Kind && t.Start == r.Start && t.End == r.End))
            return new(false, "You already have a request for these dates.");
        if (r.Kind == "WFH")
        {
            if (!p.WfhEligible) return new(false, "This work pattern does not permit WFH.");
            if (others.Any(t => t.Holds && t.Kind == "WFH" && Monday(t.Start) == Monday(r.Start)))
                return new(false, "One WFH day per week. Change your existing booking to move it.");
            if (!review && r.Sequence == 0 && s.Now < Open(s, r.Start))
                return new(false, $"Booking opens {Open(s, r.Start):ddd d MMM yyyy, HH:mm} department time.");
            if (!review && r.ReleaseAt is { } release && s.Now < release && r.PriorityScore > 0)
                return new(false, $"Priority access is reserved for people without a recent or later competitive day. Release {release:ddd d MMM, HH:mm}.", true);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(r.LeaveType)) return new(false, "Select an available leave type.");
            foreach (var period in r.Dates.GroupBy(d => d.Year))
            {
                var days = Balance(s, p.Id, r.LeaveType, period.Key, r.Id, r.ReplacesId);
                if (days == null) return new(false, $"No {period.Key} planning balance. Contact your administrator.");
                if (days < r.DaysIn(period.Key)) return new(false, $"Only {days:0.##} planning days available in {period.Key}.");
            }
        }
        if (r.ReviewRequired && !s.People.Any(x => EligibleReviewer(s, r, x)))
            return new(false, "No independent reviewer is available. Contact your administrator.");

        // Validate the complete replacement with its original hold credited once.
        var previous = old?.Status;
        var status = r.Status;
        var preview = !s.Requests.Contains(r);
        try
        {
            if (old != null) old.Status = "Replaced";
            if (preview) s.Requests.Add(r);
            r.Status = "Planned";
            foreach (var day in r.Dates)
            {
                var problem = Scheduling.Check(s, day, p.UnitId);
                if (problem != null)
                {
                    var unknown = problem.StartsWith("Incomplete", StringComparison.Ordinal);
                    return new(false, $"{day:ddd d MMM} · {problem}", !unknown && !r.Exception, unknown, day);
                }
            }
        }
        finally
        {
            if (preview) s.Requests.Remove(r);
            r.Status = status;
            if (old != null) old.Status = previous!;
        }
        return new(true, r.ReviewRequired ? "Coverage available. Independent review is required." : "Coverage available.");
    }

    public static IReadOnlyList<PlanInput> Alternatives(State s, PlanInput input)
    {
        var length = Build(s, input).Dates.Count;
        var result = new List<PlanInput>();
        if (length == 0 || input.Exception) return result;
        for (var offset = 1; offset <= 30 && result.Count < 3; offset++)
        {
            if (input.Start.DayNumber + offset > DateOnly.MaxValue.DayNumber) break;
            var from = input.Start.AddDays(offset);
            if (!s.Working(s.Me, from)) continue;
            var days = Range(from, DateOnly.MaxValue).Take(366 + (input.End.DayNumber - input.Start.DayNumber))
                .Where(d => s.Working(s.Me, d)).Take(length).ToList();
            if (days.Count < length) break;
            var candidate = input with { Start = from, End = days.Last() };
            if (Preview(s, candidate).Allowed) result.Add(candidate);
        }
        return result;
    }

    public static Request Submit(State s, PlanInput input, bool joinQueue = false, string receiptId = "")
    {
        var p = Actor(s);
        if (receiptId != "" && s.Requests.FirstOrDefault(r => r.PersonId == p.Id && r.ReceiptId == receiptId) is { } replay)
        {
            if (replay.Start != input.Start || replay.End != input.End || (replay.Kind == "WFH") != input.Wfh ||
                replay.LeaveType != (input.Wfh ? "" : input.LeaveType) || replay.ReplacesId != (input.ReplacesId ?? "")
                || replay.Portion != (input.Wfh ? "Full" : LeaveCodes.NormalizePortion(input.Portion))
                || replay.Exception != input.Exception || replay.ReviewRequired != (input.RequireReview || input.Exception || !input.Wfh && s.Policy.LeaveReview)
                || replay.Reason != input.Reason.Trim() || replay.QueueConsent != joinQueue)
                throw new RuleException("This receipt belongs to an earlier request. Reload and try again.");
            return replay;
        }
        Promote(s);
        var item = Build(s, input);
        var check = Check(s, item);
        if (check.Allowed && s.Requests.Any(x => x.Status == "Checking" && x.Dates.Intersect(item.Dates).Any()))
            check = new(false, "An earlier coverage check is still in progress.", Incomplete: true);
        if (!check.Allowed && !check.Incomplete && !(check.CanWait && joinQueue))
            throw new RuleException(check.Message);

        item.Sequence = ++s.Policy.NextSequence;
        item.ReceiptId = receiptId;
        item.QueueConsent = joinQueue;
        s.Requests.Add(item);
        if (check.Allowed)
        {
            Place(s, item);
            if (item.ReplacesId != "") Promote(s);
        }
        else
        {
            item.Status = check.Incomplete ? "Checking" : "Waitlisted";
            item.Resolution = check.Message;
            s.Notify(p.Id, $"{Label(item)} · {item.Status}. No new reservation yet.");
            Log(s, item);
        }
        return item;
    }

    private static string Label(Request r) => $"{r.Kind} · {r.Start:d MMM yyyy}" +
        (r.End == r.Start ? "" : $" – {r.End:d MMM yyyy}");

    private static void Log(State s, Request r) => s.Audit($"Request {r.Status}",
        $"#{r.Sequence} · {r.Id} · {r.PersonId} · {Label(r)} · requested under v{r.PolicyVersion} · score {r.FrozenScore ?? r.PriorityScore} · {r.Resolution}");

    private static void Close(State s, Request item, string status, string text)
    {
        item.Status = status;
        item.ClosedAt = s.Now;
        item.Resolution = text;
        s.Notify(item.PersonId, $"{Label(item)} · {status}. {text}");
        Log(s, item);
    }

    private static void Place(State s, Request item, bool reviewed = false)
    {
        var promoted = item.Status == "Waitlisted";
        var review = item.ReviewRequired && !reviewed;
        if (item.ReplacesId != "" && !review)
            Close(s, s.Requests.Single(t => t.Id == item.ReplacesId), "Replaced", "Your new dates are reserved.");
        item.Status = review ? item.ReplacesId == "" ? "Pending review" : "Change requested"
            : reviewed || item.Kind == "WFH" ? "Confirmed" : "Planned";
        if (item.Holds) item.AllocatedAt ??= s.Now;
        item.Resolution = item.Status == "Change requested" ? "Only the original dates are held."
            : item.Kind == "Leave" ? "Apply separately in the corporate leave system." : "Your WFH place is held.";
        if (review)
        {
            item.ReviewDue = s.Now.AddHours(s.Policy.ReviewHours);
            foreach (var reviewer in s.People.Where(p => EligibleReviewer(s, item, p)))
                s.Notify(reviewer.Id, $"Review needed for {s.Person(item.PersonId).Name} · {Label(item)}.");
        }
        s.Notify(item.PersonId, $"{(promoted ? "Promoted from queue · " : "")}{Label(item)} · {item.Status}. {item.Resolution}");
        Log(s, item);
        if (!item.Holds) return;
        foreach (var alternative in s.Requests.Where(other => Waiting(other) &&
            other.PersonId == item.PersonId && (other.Dates.Intersect(item.Dates).Any() ||
            item.Kind == "WFH" && other.Kind == "WFH" && Monday(item.Start) == Monday(other.Start))))
            Close(s, alternative, "Closed", "An alternative booking now occupies this date or weekly entitlement.");
    }

    private static bool FrozenCohort(Request item, DateTime now) =>
        item.ReleaseAt is { } release && item.SubmittedAt < release && now >= release;

    private static IOrderedEnumerable<Request> Ordered(State s, IEnumerable<Request> items) =>
        items.OrderBy(x => FrozenCohort(x, s.Now) ? x.ReleaseAt!.Value : x.SubmittedAt)
            .ThenBy(x => FrozenCohort(x, s.Now) ? x.FrozenScore ?? x.PriorityScore : int.MaxValue)
            .ThenBy(x => x.Sequence);

    public static int Position(State s, Request item)
    {
        var waiting = s.Requests.Where(x => Waiting(x) && x.Kind == item.Kind &&
            x.Dates.Intersect(item.Dates).Any());
        var ordered = item.ReleaseAt > s.Now
            ? waiting.OrderBy(x => x.PriorityScore).ThenBy(x => x.Sequence)
            : Ordered(s, waiting);
        return ordered.TakeWhile(x => x.Id != item.Id).Count() + 1;
    }

    /// <summary>The worker and interactive writes share the same transaction and queue ordering.</summary>
    public static void Promote(State s)
    {
        foreach (var r in s.Requests.Where(x => Pending(x) && !x.Escalated && x.ReviewDue <= s.Now))
        {
            r.Escalated = true;
            var owner = s.Person(r.PersonId);
            foreach (var manager in s.People.Where(p => EligibleReviewer(s, r, p)))
                s.Notify(manager.Id, $"Overdue review · {owner.Name} · {Label(r)}. Check coverage before deciding.");
            s.Notify(owner.Id, $"{Label(r)} · Review escalated. Your reservation has not changed.");
            s.Audit("Review escalated", r.Id);
        }

        foreach (var item in s.Requests.Where(x => Waiting(x) && x.ReleaseAt.HasValue))
        {
            if (item.FrozenScore != null) continue;
            var freeze = FrozenCohort(item, s.Now);
            item.PriorityScore = Rank(s, item.PersonId, item.Start, item.HistoryWeeks,
                freeze ? item.ReleaseAt : null, item.ReplacesId);
            if (freeze)
            {
                item.FrozenScore = item.PriorityScore;
                s.Audit("Priority fixed", $"#{item.Sequence} · score {item.PriorityScore} · release {item.ReleaseAt:O}");
            }
        }

        var unresolved = new HashSet<DateOnly>();
        var ordered = Ordered(s, s.Requests.Where(Waiting)).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var item = ordered[i];
            if (!Waiting(item) || item.Dates.Any(unresolved.Contains)) continue;
            // A winner earlier in this pass can consume a later week's priority.
            if (item.ReleaseAt > s.Now && item.FrozenScore == null)
                item.PriorityScore = Rank(s, item.PersonId, item.Start, item.HistoryWeeks, except: item.ReplacesId);
            var result = Check(s, item);
            if (result.Allowed)
            {
                Place(s, item);
                // A successful swap can free a place an earlier waiter was just denied.
                // Revisit the head before offering it to anyone else. The winner has left the queue.
                if (item.ReplacesId != "" && item.Holds) i = -1;
            }
            else if (result.Incomplete)
            {
                unresolved.UnionWith(item.Dates);
                item.Status = "Checking";
                item.Resolution = result.Message;
            }
            else if (result.CanWait && item.QueueConsent)
            {
                item.Status = "Waitlisted";
                item.Resolution = result.Message;
            }
            else Close(s, item, "Closed", result.Message);
        }
    }

    public static void Cancel(State s, string id)
    {
        var actor = Actor(s);
        var item = s.Requests.SingleOrDefault(r => r.Id == id && r.PersonId == actor.Id)
            ?? throw new RuleException("Your request could not be found.");
        if (item.Status == "Cancelled") return;
        if (!CanCancel(s, item)) throw new RuleException("This request cannot be cancelled here.");
        Close(s, item, "Cancelled", item.Kind == "Leave"
            ? "Check the corporate leave system separately." : "Planning record updated.");
        foreach (var proposal in s.Requests.Where(r => r.ReplacesId == item.Id && (Waiting(r) || Pending(r))))
            Close(s, proposal, "Closed", "The original booking was cancelled.");
        Promote(s);
    }

    public static void Review(State s, string id, bool approve, string reason)
    {
        var reviewer = Actor(s);
        var r = s.Requests.SingleOrDefault(x => x.Id == id);
        if (r == null || !CanReview(s, r)) throw new RuleException("No review is available to you.");
        if (NeedsReconciliation(s, r))
            throw new RuleException("This reservation has started. Reconcile it without releasing past days.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 350)
            throw new RuleException("Give an operational decision reason, up to 350 characters.");
        if (approve)
        {
            var result = Check(s, r, review: true);
            if (!result.Allowed) throw new RuleException(result.Message);
        }
        r.DecisionBy = reviewer.Id;
        r.ReviewReason = reason.Trim();
        if (approve) Place(s, r, reviewed: true);
        else Close(s, r, "Declined", r.Status == "Change requested"
            ? "Your original dates are still held." : "This hold was released.");
        Promote(s);
    }

    public static void Reconcile(State s, string id, string evidence)
    {
        var reviewer = Actor(s);
        var r = s.Requests.SingleOrDefault(x => x.Id == id);
        if (r == null || !CanReview(s, r) || !NeedsReconciliation(s, r))
            throw new RuleException("No elapsed reservation is available to reconcile.");
        if (string.IsNullOrWhiteSpace(evidence) || evidence.Trim().Length > 350)
            throw new RuleException("Give the reconciliation reference, up to 350 characters.");

        var owner = s.Person(r.PersonId);
        var started = r.Dates.Where(d => d.ToDateTime(TimeOnly.MinValue).AddMinutes(owner.Start) <= s.Now).ToList();
        var history = new Request
        {
            PersonId = owner.Id, Kind = r.Kind, LeaveType = r.LeaveType, Portion = r.Portion,
            Start = started.Min(), End = started.Max(), Dates = started,
            Sequence = ++s.Policy.NextSequence, PolicyVersion = r.PolicyVersion, Status = "Planned",
            SubmittedAt = r.SubmittedAt, AllocatedAt = r.AllocatedAt, DecisionBy = reviewer.Id,
            ReviewReason = evidence.Trim(), ReplacesId = r.Id, PriorityScore = r.PriorityScore,
            Resolution = $"Started days retained from #{r.Sequence}. Verify usage against the official record."
        };
        s.Requests.Add(history);
        r.DecisionBy = reviewer.Id;
        r.ReviewReason = history.ReviewReason;
        Close(s, r, "Reconciled", $"{started.Count} started day(s) retained. {r.Dates.Count - started.Count} future day(s) released.");
        Log(s, history);
        Promote(s);
    }

    public static void Emergency(State s, string personId, DateOnly day, string reason)
    {
        var actor = Actor(s);
        var employee = s.Person(personId);
        if (actor.Id == employee.Id || !actor.CanManage(employee.UnitId))
            throw new RuleException("An independent supervisor must record this incident.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 350)
            throw new RuleException("Give an operational reason, up to 350 characters.");
        if (day < s.Today || !s.Working(employee, day)) throw new RuleException("Choose a current or future workday.");

        var existing = s.Requests.SingleOrDefault(r => r.PersonId == personId && r.Holds && r.Dates.Contains(day));
        if (existing?.Kind == "Leave") throw new RuleException("The person is already recorded as away.");
        if (existing != null) Close(s, existing, "Cancelled", "The supervisor has recorded an emergency absence.");
        var absence = new Request
        {
            PersonId = personId, Start = day, End = day, Dates = [day], Kind = "Leave",
            Emergency = true, Status = "Planned", Reason = reason.Trim(), DecisionBy = actor.Id,
            Sequence = ++s.Policy.NextSequence, SubmittedAt = s.Now, AllocatedAt = s.Now, PolicyVersion = s.Policy.Version
        };
        s.Requests.Add(absence);
        // A real absence is a fact. A shortage requires repair, never a fictional return to work.
        var risk = Scheduling.Check(s, day, employee.UnitId);
        absence.Resolution = risk == null ? "Check leave balance separately." : $"Coverage at risk · {risk}";
        s.Notify(employee.Id, $"{day:d MMM} · Emergency absence recorded. Reconcile your leave in the corporate system.");
        foreach (var manager in s.People.Where(x => x.CanManage(employee.UnitId) && x.Id != personId))
            s.Notify(manager.Id, $"{employee.Name} · {day:d MMM} · Emergency absence. {absence.Resolution}");
        Log(s, absence);
        Promote(s);
    }

    public static void ReadNotices(State s)
    {
        var actor = Actor(s);
        foreach (var item in s.Notices.Where(n => n.PersonId == actor.Id)) item.Read = true;
    }
}
