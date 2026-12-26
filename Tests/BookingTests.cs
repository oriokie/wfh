namespace Workforce.Tests;

public class BookingTests
{
    static readonly DateOnly Monday = new(2030, 3, 4);
    static readonly DateOnly Tuesday = Monday.AddDays(1);
    static readonly DateOnly Friday = Monday.AddDays(4);
    static PlanInput Wfh(DateOnly day) => new(true, day, day);
    static PlanInput Leave(DateOnly day, int days = 1) => new(false, day, day.AddDays(days - 1), "Test");

    static State Fixture()
    {
        var s = new State { Now = new(2030, 2, 21, 11, 0, 0) };
        s.Units.Add(new Unit { Id = "C", Name = "Clearing", WfhCap = 3, MinOffice = 5, MaxAway = 8 });
        foreach (var skill in new [] { "Inputter", "Maker" })
            s.Roles.Add(new Role { Name = skill, UnitId = "C", Skill = skill });
        for (var id = 1; id <= 8; id++)
        {
            var p = new Person { Id = $"C{id}", Name = $"Person {id}", UnitId = "C",
                Access = id == 1 ? "Supervisor" : "Employee" };
            if (id <= 4) p.Skills = id switch { 3 => ["Inputter"], 4 => ["Maker"], _ => ["Inputter", "Maker"] };
            s.People.Add(p);
            s.Accounts.Add(new LeaveAccount { PersonId = p.Id, Year = 2030, Days = 5, LeaveType = "Test" });
        }
        s.Me = s.Person("C5");
        return s;
    }

    static void History(State s, string id, params DateOnly[] dates)
    {
        foreach (var date in dates)
            s.Requests.Add(new Request { PersonId = id, Kind = "WFH", Status = "Confirmed",
                Start = date, End = date, Dates = [date], AllocatedAt = date.ToDateTime(TimeOnly.MinValue).AddDays(-7) });
    }

    [Fact]
    public void WindowOpensAtNineAndWeeklyClaimIsExclusive()
    {
        var s = Fixture();
        s.Now = new(2030, 2, 4, 8, 59, 59);
        Assert.Throws<RuleException>(() => Bookings.Submit(s, Wfh(Monday), true));
        s.Now = s.Now.AddSeconds(1);
        var first = Bookings.Submit(s, Wfh(Monday), receiptId: "a");
        Assert.Same(first, Bookings.Submit(s, Wfh(Monday), receiptId: "a"));
        Assert.Throws<RuleException>(() => Bookings.Submit(s, Wfh(Tuesday), receiptId: "a"));
        s.Now = s.Now.AddDays(2);
        Assert.Throws<RuleException>(() => Bookings.Submit(s, Wfh(Tuesday)));
        Assert.Single(s.Requests);
    }

    [Fact]
    public void CompetitiveHistoryIncludesPreviousFutureWeeksAndPreventsReverseBooking()
    {
        var s = Fixture();
        History(s, "C5", new(2029,12,28), new(2030,1,7), new(2030,1,18), new(2030,1,23), new(2030,2,22));
        Assert.Equal(3, Bookings.Score(s, "C5", Monday));
        s.Now = new(2030, 3, 1, 10, 0, 0);
        s.Me = s.Person("C6");
        Bookings.Submit(s, Wfh(Monday.AddDays(21)));
        Assert.Equal("Waitlisted", Bookings.Submit(s, Wfh(Monday.AddDays(14)), true).Status);
        Assert.Equal("Waitlisted", Bookings.Submit(s, Wfh(Monday.AddDays(7)), true).Status);
    }

    [Fact]
    public void ReleaseUsesOperatingDaysAndPreservesRankAcrossCancellation()
    {
        var s = Fixture();
        s.Unit("C").WfhCap = 1;
        s.Rules.Add(new DayRule { Date = Monday.AddDays(-3), Closed = true });
        Assert.Equal(new DateTime(2030,2,27,12,0,0), Bookings.Release(s, Monday));
        History(s, "C5", Monday.AddDays(-14), Monday.AddDays(-21));
        History(s, "C6", Monday.AddDays(-14));
        History(s, "C7", Monday.AddDays(-14));
        var first = Bookings.Submit(s, Wfh(Monday), true);
        s.Me = s.Person("C6");
        var second = Bookings.Submit(s, Wfh(Monday), true);
        s.Me = s.Person("C7");
        var third = Bookings.Submit(s, Wfh(Monday), true);
        Assert.All(new[] {first, second, third}, item => Assert.False(item.Holds));
        s.Now = new(2030, 2, 27, 12, 0, 0);
        Bookings.Promote(s);
        Assert.True(second.Holds);
        Assert.Equal(1, Bookings.Position(s, third));
        s.Me = s.Person("C8");
        var late = Bookings.Submit(s, Wfh(Monday), true);
        s.Me = s.Person("C6");
        Bookings.Cancel(s, second.Id);
        Bookings.Promote(s);
        Assert.True(third.Holds);
        Assert.False(first.Holds || late.Holds);
        Assert.Single(s.Notices, n => n.PersonId == "C7" && n.Text.Contains("Promoted"));
    }

    [Fact]
    public void PriorityExpiresForUnclaimedPlaces()
    {
        var s = Fixture();
        s.Unit("C").WfhCap = 1;
        History(s, "C5", Friday.AddDays(-14));
        Assert.True(Bookings.Preview(s, Wfh(Friday)).CanWait);
        s.Me = s.Person("C6");
        Assert.True(Bookings.Preview(s, Wfh(Friday)).Allowed);
        s.Me = s.Person("C5");
        s.Now = new(2030, 3, 6, 13, 0, 0);
        Assert.True(Bookings.Submit(s, Wfh(Friday)).Holds);
        s.Me = s.Person("C6");
        Assert.False(Bookings.Submit(s, Wfh(Friday), true).Holds);
    }

    [Fact]
    public void PromotionRechecksDistinctRolesAndStrandedEntitlements()
    {
        var s = Fixture();
        s.Unit("C").WfhCap = 1;
        var original = Bookings.Submit(s, Wfh(Tuesday));
        s.Me = s.Person("C1");
        var required = Bookings.Submit(s, Wfh(Tuesday), true);
        s.Me = s.Person("C6");
        var duplicate = Bookings.Submit(s, Wfh(Tuesday), true);
        Bookings.Submit(s, Wfh(Tuesday.AddDays(1)));
        Assert.Equal("Closed", duplicate.Status);
        s.Me = s.Person("C7");
        var eligible = Bookings.Submit(s, Wfh(Tuesday), true);
        s.Person("C3").Skills.Clear();
        s.Person("C4").Skills.Clear();
        s.Me = s.Person("C5");
        s.Now = new(2030,3,5,8,59,0);
        Bookings.Cancel(s, original.Id);
        Assert.False(required.Holds);
        Assert.True(eligible.Holds);
    }

    [Fact]
    public void LeaveReservesWholeWorkdaysAndNeverRequestsApprovalByDefault()
    {
        var s = Fixture();
        s.Rules.Add(new DayRule { Date = Monday.AddDays(7), Closed = true });
        var p = Bookings.Submit(s, Leave(Friday, 5));
        Assert.Equal("Planned", p.Status);
        Assert.Equal(new[] { Friday, Friday.AddDays(4) }, p.Dates);
        Assert.Equal(3, Bookings.Available(s, "C5", "Test", 2030));
        Assert.DoesNotContain(s.Notices, n => n.PersonId == "C1");
        Assert.Throws<RuleException>(() => Bookings.Submit(s, Wfh(Friday)));
        Assert.Throws<RuleException>(() => Bookings.Submit(s, Leave(Friday)));
        Assert.Throws<RuleException>(() => Bookings.Submit(s, Leave(Monday, 4)));
        Assert.Throws<RuleException>(() => Bookings.Submit(s, Leave(Monday, 0)));
        Bookings.Cancel(s, p.Id);
        Bookings.Cancel(s, p.Id);
        Assert.Equal(5, Bookings.Available(s, "C5", "Test", 2030));
    }

    [Fact]
    public void LeaveQueueWaitsForEveryDateAndPromotesTheFirstEligibleRange()
    {
        var s = Fixture();
        s.Unit("C").MaxAway = 1;
        var full = Bookings.Submit(s, Leave(Tuesday));
        s.Me = s.Person("C6");
        var range = Leave(Monday, 3);
        var waiting = Bookings.Submit(s, range, true);
        Assert.False(waiting.Holds);
        Assert.Equal(5, Bookings.Available(s, "C6", "Test", 2030));
        Assert.Equal(3, Bookings.Alternatives(s, range).Count);
        s.Me = s.Person("C7");
        var later = Bookings.Submit(s, range, true);
        s.Me = s.Person("C5");
        Bookings.Cancel(s, full.Id);
        Assert.True(waiting.Holds);
        Assert.False(later.Holds);
        Assert.Equal(2, Bookings.Available(s, "C6", "Test", 2030));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReviewDoesNotChargeTwiceOrAllowSelfApproval(bool approve)
    {
        var s = Fixture();
        s.Policy.LeaveReview = true;
        var hold = Bookings.Submit(s, Leave(Monday, 2));
        Assert.Equal("Pending review", hold.Status);
        Assert.Equal(3, Bookings.Available(s, "C5", "Test", 2030));
        Assert.Throws<RuleException>(() => Bookings.Review(s, hold.Id, approve, "Self"));
        s.Me = s.Person("C1");
        Assert.Throws<RuleException>(() => Bookings.Review(s, hold.Id, approve, " "));
        Bookings.Review(s, hold.Id, approve, "Coverage decision");
        Assert.Equal(approve ? 3 : 5, Bookings.Available(s, "C5", "Test", 2030));
        Assert.Throws<RuleException>(() => Bookings.Cancel(s, hold.Id));
    }

    [Fact]
    public void PendingChangeKeepsOriginalDatesAndRevalidatesAtDecision()
    {
        var s = Fixture();
        var original = Bookings.Submit(s, Leave(Monday, 2));
        s.Policy.LeaveReview = true;
        var replacement = Bookings.Submit(s, Leave(Friday) with { ReplacesId = original.Id });
        Assert.Equal("Change requested", replacement.Status);
        Assert.True(original.Holds);
        Assert.False(replacement.Holds);
        Assert.Equal(3, Bookings.Available(s, "C5", "Test", 2030));
        s.Me = s.Person("C1");
        s.Unit("C").MaxAway = 0;
        Assert.Throws<RuleException>(() => Bookings.Review(s, replacement.Id, true, "Check"));
        Assert.True(original.Holds);
        s.Unit("C").MaxAway = 1;
        Bookings.Review(s, replacement.Id, true, "Coverage verified");
        Assert.False(original.Holds);
        Assert.True(replacement.Holds);
        Assert.Equal(4, Bookings.Available(s, "C5", "Test", 2030));
    }

    [Fact]
    public void CrossYearBalancesMustBothExist()
    {
        var s = Fixture();
        var date = new DateOnly(2030,12,31);
        Assert.Throws<RuleException>(() => Bookings.Submit(s, Leave(date, 2)));
        s.Accounts.Add(new LeaveAccount { PersonId = s.Me.Id, Year = 2031, Days = 2, LeaveType = "Test" });
        Bookings.Submit(s, Leave(date, 2));
        Assert.Equal(4, Bookings.Available(s, "C5", "Test", 2030));
        Assert.Equal(1, Bookings.Available(s, "C5", "Test", 2031));
    }

    [Fact]
    public void AQueuedSwapFreesTheOldDayForTheEarliestEligibleWaiter()
    {
        var s = Fixture();
        s.Unit("C").WfhCap = 1;
        var original = Bookings.Submit(s, Wfh(Tuesday));
        var wednesday = Tuesday.AddDays(1);
        s.Me = s.Person("C6");
        var other = Bookings.Submit(s, Wfh(wednesday));
        s.Me = s.Person("C7");
        var earlier = Bookings.Submit(s, Wfh(Tuesday), true);
        s.Me = s.Person("C5");
        var change = Bookings.Submit(s, Wfh(wednesday) with { ReplacesId = original.Id }, true);
        s.Me = s.Person("C8");
        var later = Bookings.Submit(s, Wfh(Tuesday), true);
        s.Me = s.Person("C6");
        Bookings.Cancel(s, other.Id);
        Assert.True(change.Holds);
        Assert.True(earlier.Holds);
        Assert.False(later.Holds);
    }

    [Fact]
    public void LeadingOffDaysDoNotExpireAQueuedRangeBeforeItsFirstShift()
    {
        var s = Fixture();
        s.Unit("C").MaxAway = 1;
        var first = Bookings.Submit(s, Leave(Monday));
        s.Me = s.Person("C6");
        var waiting = Bookings.Submit(s, Leave(Monday.AddDays(-2), 3), true);
        s.Now = new(2030, 3, 4, 8, 0, 0);
        s.Me = s.Person("C5");
        Bookings.Cancel(s, first.Id);
        Assert.True(waiting.Holds);
        Assert.Equal(Monday, Assert.Single(waiting.Dates));
    }

    [Fact]
    public void ManagerOnlyExceptionEscalatesOnlyToEligibleManagers()
    {
        var s = Fixture();
        s.Person("C2").Access = "Manager";
        s.Policy.ManagerExceptions = true;
        s.Policy.ReviewHours = 1;
        s.Now = new(2030, 3, 5, 11, 0, 0);
        var item = Bookings.Submit(s, Wfh(Tuesday) with { Exception = true, Reason = "Late location change" });
        s.Now = s.Now.AddHours(2);
        Bookings.Promote(s);
        Assert.True(item.Escalated);
        Assert.DoesNotContain(s.Notices, n => n.PersonId == "C1");
        Assert.Contains(s.Notices, n => n.PersonId == "C2" && n.Text.Contains("Overdue"));
    }

    [Fact]
    public void OnePassCannotAwardConsecutivePriorityDays()
    {
        var s = Fixture();
        s.Unit("C").WfhCap = 0;
        var first = Bookings.Submit(s, Wfh(Monday), true);
        var second = Bookings.Submit(s, Wfh(Monday.AddDays(7)), true);
        s.Unit("C").WfhCap = 1;
        Bookings.Promote(s);
        Assert.True(first.Holds);
        Assert.False(second.Holds);
        Assert.Equal(1, second.PriorityScore);
    }

    [Fact]
    public void OverdueReviewCannotReleaseStartedDays()
    {
        var s = Fixture();
        s.Policy.LeaveReview = true;
        var hold = Bookings.Submit(s, Leave(Monday,3));
        s.Me = s.Person("C1");
        s.Now = new(2030,3,5,10,0,0);
        Bookings.Promote(s);
        Assert.True(hold.Escalated);
        Assert.Throws<RuleException>(() => Bookings.Review(s, hold.Id, false, "Retroactive"));
        Assert.Throws<RuleException>(() => Bookings.Reconcile(s, hold.Id, ""));
        Bookings.Reconcile(s, hold.Id, "Source 17");
        Assert.Equal("Reconciled", hold.Status);
        Assert.Equal(3, Bookings.Available(s, "C5", "Test", 2030));
        var past = Assert.Single(s.Requests, r => r.Holds);
        Assert.Equal(new[] { Monday, Tuesday }, past.Dates);
        Assert.Equal(hold.Id, past.ReplacesId);
        Assert.Throws<RuleException>(() => Bookings.Reconcile(s, hold.Id, "Source 17"));
    }

    [Fact]
    public void EmergencyPersistsAnIncidentEvenWhenCoverIsImpossible()
    {
        var s = Fixture();
        s.Unit("C").MinOffice = 8;
        Assert.Throws<RuleException>(() => Bookings.Emergency(s, "C6", Tuesday, "Test"));
        s.Me = s.Person("C1");
        Assert.Throws<RuleException>(() => Bookings.Emergency(s, "C6", Tuesday, " "));
        Bookings.Emergency(s, "C6", Tuesday, "Operational emergency");
        Assert.Equal("Away", s.Status(s.Person("C6"), Tuesday));
        Assert.Contains("at risk", s.Requests.Single().Resolution);
        Assert.Equal(5, Bookings.Available(s, "C6", "Test", 2030));
    }
}
