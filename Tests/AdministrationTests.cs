namespace Workforce.Tests;

public class AdministrationTests
{
    static State Fixture()
    {
        var s = Seed.Example(new DateTime(2030,3,4,7,0,0, DateTimeKind.Utc));
        s.Me = s.Person("lee");
        return s;
    }
    static void Apply(State s, Entity item, bool remove = false) =>
        Administration.Apply(s, item, "Operations review 17", s.Policy.Version, remove);

    [Fact]
    public void EmployeeAndSupervisorCannotSimulateOrChangePolicy()
    {
        var s = Fixture();
        var copy = Administration.Copy(s.Policy);
        copy.LeaveReview = true;
        foreach (var id in new[] { "maya", "jo", "ali" })
        {
            s.Me = s.Person(id);
            Assert.Throws<RuleException>(() => Administration.Simulate(s, copy));
            Assert.Throws<RuleException>(() => Apply(s, copy));
        }
        Assert.False(s.Policy.LeaveReview);
    }

    [Fact]
    public void ReviewConfigurationIsVersionedAndProspective()
    {
        var s = Fixture();
        s.Me = s.Person("maya");
        var first = Bookings.Submit(s, new(false, s.Today.AddDays(7), s.Today.AddDays(7), "Example leave"));
        s.Me = s.Person("lee");
        var copy = Administration.Copy(s.Policy);
        copy.LeaveReview = true;
        var version = copy.Version;
        Assert.Contains("eligible", Administration.Simulate(s, copy));
        Assert.False(s.Policy.LeaveReview);
        Assert.Throws<RuleException>(() => Administration.Apply(s, copy, "", version));
        Apply(s, copy);
        Assert.Throws<RuleException>(() => Administration.Apply(s, copy, "Stale", version));
        Assert.Equal("Planned", first.Status);
        Assert.Contains(s.History, a => a.Version == version + 1 && a.Action == "Policy updated");
        s.Me = s.Person("maya");
        var next = Bookings.Submit(s, new(false, s.Today.AddDays(8), s.Today.AddDays(8), "Example leave"));
        Assert.Equal("Pending review", next.Status);
    }

    [Fact]
    public void NewUnitRequiresPeopleAndQualifiedCoverBeforeActivation()
    {
        var s = Fixture();
        var unit = new Unit { Name = "Settlement", Active = false, MinOffice = 1, MinStaff = 1, WfhCap = 1 };
        Apply(s, unit);
        var role = new Role { UnitId = unit.Id, Skill = "Validator", Name = "Validate" };
        Apply(s, role);
        unit.Active = true;
        Assert.Throws<RuleException>(() => Apply(s, unit));
        var employee = new Person { Subject = Guid.NewGuid().ToString(), UnitId = unit.Id, Name = "Test person" };
        Apply(s, employee);
        Assert.Throws<RuleException>(() => Apply(s, unit));
        employee.Skills.Add("Validator");
        Apply(s, employee);
        Apply(s, unit);
        Assert.True(s.Unit(unit.Id).Active);
        employee.QualifiedUntil = s.Today;
        Assert.Throws<RuleException>(() => Apply(s, employee));
        Assert.Null(s.Person(employee.Id).QualifiedUntil);
    }

    [Fact]
    public void DateExceptionsCannotEraseCommittedWork()
    {
        var s = Fixture();
        var rule = new DayRule { Date = s.Today.AddDays(2), Name = "Public holiday", Closed = true };
        Assert.Throws<RuleException>(() => Apply(s, rule));
        Assert.Empty(s.Rules);
        rule.Date = s.Today.AddDays(9);
        Apply(s, rule);
        Assert.False(s.Open("clearing", rule.Date));
        Assert.Throws<RuleException>(() => Apply(s, new DayRule { Date = rule.Date, Name = "Duplicate" }));
        Apply(s, rule, remove: true);
        Assert.True(s.Open("clearing", rule.Date));
    }

    [Fact]
    public void ReconciliationRejectsOverdrawAndPreservesAnExistingHold()
    {
        var s = Fixture();
        var account = Administration.Copy(s.Accounts.First(a => a.PersonId == "rae" && a.Year == 2030));
        account.Days = 0;
        Assert.Throws<RuleException>(() => Apply(s, account));
        account.Days = 3;
        Apply(s, account);
        Assert.Equal(2, Bookings.Available(s, "rae", account.LeaveType, 2030));
        var duplicate = Administration.Copy(account);
        duplicate.Id = Guid.NewGuid().ToString();
        Assert.Throws<RuleException>(() => Apply(s, duplicate));
    }

    [Fact]
    public void EmptySkillTokensCannotMakeEveryoneQualifiedForAMandatoryRole()
    {
        var s = Fixture();
        var candidate = new Role { UnitId = "clearing", Name = "Sign-off", Skill = " , , " };
        Assert.Throws<RuleException>(() => Apply(s, candidate));
        Assert.DoesNotContain(s.Roles, r => r.Id == candidate.Id);
    }

    [Fact]
    public void UnsafeRestrictionsAndIdentityReassignmentAreBlocked()
    {
        var s = Fixture();
        var person = Administration.Copy(s.Person("nia"));
        person.Subject = "other";
        Assert.Throws<RuleException>(() => Apply(s, person));
        person.Subject = "nia";
        person.WfhEligible = false;
        Assert.Throws<RuleException>(() => Apply(s, person));
        person = Administration.Copy(s.Me);
        person.Active = false;
        Assert.Throws<RuleException>(() => Apply(s, person));
        var policy = Administration.Copy(s.Policy);
        policy.DailyCap = 0;
        Assert.Throws<RuleException>(() => Apply(s, policy));
        Assert.Equal(4, s.Policy.DailyCap);
    }
}
